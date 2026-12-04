#!/usr/bin/env python3
"""Link the freestanding retrohub_emu object into an Android .so or a Windows .dll.

The NDK and llvm lld are not required for the adapter library. Dolphin, ARMSX2,
and PCSX2 are still linked by CMake when their source directories are passed.
"""

import struct
import sys
from pathlib import Path

PAGE = 0x4000
PUBLIC = (
    "rh_emu_create",
    "rh_emu_start",
    "rh_emu_resize",
    "rh_emu_pause",
    "rh_emu_resume",
    "rh_emu_stop",
    "rh_emu_destroy",
    "rh_emu_last_error",
    "rh_window_from_surface",
)


def align(value, boundary):
    return (value + boundary - 1) & ~(boundary - 1)


def u32(data, offset):
    return struct.unpack_from("<I", data, offset)[0]


def u64(data, offset):
    return struct.unpack_from("<Q", data, offset)[0]


def cstr(data, offset):
    end = data.index(b"\0", offset)
    return data[offset:end].decode()


def patch_adrp(insn, place, target):
    delta = (target & ~0xFFF) - (place & ~0xFFF)
    imm = delta >> 12
    if imm < -0x100000 or imm > 0xFFFFF:
        raise SystemExit(f"ADRP out of range at {place:#x}")
    imm &= 0x1FFFFF
    insn &= ~((0x7FFFF << 5) | (0x3 << 29))
    insn |= ((imm >> 2) << 5) | ((imm & 3) << 29)
    return insn


def patch_lo12(insn, target, shift):
    imm = (target & 0xFFF) >> shift
    insn &= ~(0xFFF << 10)
    insn |= (imm & 0xFFF) << 10
    return insn


def patch_branch26(insn, place, target):
    delta = target - place
    if delta & 3:
        raise SystemExit(f"branch target is not aligned at {place:#x}")
    imm = delta >> 2
    if imm < -0x2000000 or imm >= 0x2000000:
        raise SystemExit(f"branch out of range at {place:#x}")
    return (insn & ~0x3FFFFFF) | (imm & 0x3FFFFFF)


def gnu_hash(name):
    value = 5381
    for byte in name.encode():
        value = ((value * 33) + byte) & 0xFFFFFFFF
    return value


def sysv_hash(name):
    value = 0
    for byte in name.encode():
        value = (value * 16 + byte) & 0xFFFFFFFF
        value = (value ^ (value >> 24) ^ (value & 0xF0000000)) & 0xFFFFFFFF
    return value


class ElfObject:
    def __init__(self, data):
        if data[:4] != b"\x7fELF" or data[4] != 2 or data[5] != 1:
            raise SystemExit("expected a little-endian ELF64 object")
        self.data = data
        self.e_shoff = u64(data, 40)
        self.e_shentsize = struct.unpack_from("<H", data, 58)[0]
        self.e_shnum = struct.unpack_from("<H", data, 60)[0]
        self.e_shstrndx = struct.unpack_from("<H", data, 62)[0]
        self.sections = [self._section(i) for i in range(self.e_shnum)]
        names = self.sections[self.e_shstrndx]
        for section in self.sections:
            section["name"] = cstr(self.blob(names), section["name_off"])
        symtab = next(section for section in self.sections if section["name"] == ".symtab")
        strtab = self.sections[symtab["link"]]
        self.symbols = []
        blob = self.blob(symtab)
        for index in range(0, len(blob), 24):
            name_off, info, _other, shndx, value, size = struct.unpack_from("<IBBHQQ", blob, index)
            self.symbols.append(
                {
                    "name": cstr(self.blob(strtab), name_off) if name_off else "",
                    "info": info,
                    "shndx": shndx,
                    "value": value,
                    "size": size,
                }
            )

    def _section(self, index):
        offset = self.e_shoff + index * self.e_shentsize
        name_off, kind, flags, _addr, file_off, size, link, info, addralign, entsize = struct.unpack_from(
            "<IIQQQQIIQQ", self.data, offset
        )
        return {
            "name_off": name_off,
            "kind": kind,
            "flags": flags,
            "offset": file_off,
            "size": size,
            "link": link,
            "info": info,
            "align": addralign or 1,
        }

    def blob(self, section):
        if section["kind"] == 8:
            return b""
        return self.data[section["offset"] : section["offset"] + section["size"]]


def link_elf(obj: ElfObject, output: Path):
    text = next(section for section in obj.sections if section["name"] == ".text")
    rodata = next(section for section in obj.sections if section["name"] == ".rodata.str1.1")
    bss = next(section for section in obj.sections if section["name"] == ".bss")
    rela = next(section for section in obj.sections if section["name"] == ".rela.text")

    text_bytes = bytearray(obj.blob(text))
    ro_bytes = bytearray(obj.blob(rodata))
    header_size = 64 + 3 * 56
    cursor = align(header_size, text["align"])
    text_addr = cursor
    cursor += len(text_bytes)
    cursor = align(cursor, rodata["align"])
    ro_addr = cursor
    cursor += len(ro_bytes)
    cursor = align(cursor, 8)
    bss_addr = align(max(cursor, PAGE), PAGE)
    if bss_addr < cursor:
        raise SystemExit("bss overlaps the loadable file image")

    section_addr = {}
    for index, section in enumerate(obj.sections):
        if section["name"] == ".text":
            section_addr[index] = text_addr
        elif section["name"] == ".rodata.str1.1":
            section_addr[index] = ro_addr
        elif section["name"] == ".bss":
            section_addr[index] = bss_addr

    def symbol_addr(symbol):
        if symbol["shndx"] == 0:
            raise SystemExit(f"undefined symbol {symbol['name']}")
        base = section_addr.get(symbol["shndx"])
        if base is None:
            raise SystemExit(f"symbol {symbol['name']} is not in a linked section")
        return base + symbol["value"]

    relocs = obj.blob(rela)
    for index in range(0, len(relocs), 24):
        place_off, info, addend = struct.unpack_from("<QQq", relocs, index)
        kind = info & 0xFFFFFFFF
        symbol = obj.symbols[info >> 32]
        place = text_addr + place_off
        target = symbol_addr(symbol) + addend
        insn = struct.unpack_from("<I", text_bytes, place_off)[0]
        if kind == 275:  # R_AARCH64_ADR_PREL_PG_HI21
            insn = patch_adrp(insn, place, target)
        elif kind == 277:  # R_AARCH64_ADD_ABS_LO12_NC
            insn = patch_lo12(insn, target, 0)
        elif kind == 278:  # R_AARCH64_LDST8_ABS_LO12_NC
            insn = patch_lo12(insn, target, 0)
        elif kind == 283:  # R_AARCH64_CALL26
            insn = patch_branch26(insn, place, target)
        elif kind == 284:  # R_AARCH64_LDST16_ABS_LO12_NC
            insn = patch_lo12(insn, target, 1)
        elif kind == 285:  # R_AARCH64_LDST32_ABS_LO12_NC
            insn = patch_lo12(insn, target, 2)
        elif kind == 286:  # R_AARCH64_LDST64_ABS_LO12_NC
            insn = patch_lo12(insn, target, 3)
        else:
            raise SystemExit(f"unsupported ELF relocation {kind}")
        struct.pack_into("<I", text_bytes, place_off, insn)

    exports = []
    for symbol in obj.symbols:
        if symbol["name"] in PUBLIC and symbol["shndx"] != 0:
            exports.append((symbol["name"], symbol_addr(symbol)))
    if [name for name, _addr in exports] != [name for name in PUBLIC if name in dict(exports)]:
        missing = [name for name in PUBLIC if name not in dict(exports)]
        if missing:
            raise SystemExit(f"missing exports: {missing}")
    exports.sort(key=lambda item: item[0])

    dynstr = bytearray(b"\0")
    str_off = {}
    for name, _addr in exports:
        str_off[name] = len(dynstr)
        dynstr += name.encode() + b"\0"
    soname_off = len(dynstr)
    dynstr += b"libretrohub_emu.so\0"

    dynsym = bytearray(24)
    for name, addr in exports:
        dynsym.extend(struct.pack("<IBBHQQ", str_off[name], (1 << 4) | 2, 0, 1, addr, 0))

    nbuckets = 1
    sysv = struct.pack("<II", nbuckets, len(exports) + 1)
    buckets = [0] * nbuckets
    chains = [0] * (len(exports) + 1)
    for index, (name, _addr) in enumerate(exports, start=1):
        bucket = sysv_hash(name) % nbuckets
        chains[index] = buckets[bucket]
        buckets[bucket] = index
    sysv += struct.pack("<" + "I" * nbuckets, *buckets)
    sysv += struct.pack("<" + "I" * len(chains), *chains)

    bloom_shift = 6
    bloom_size = 2
    bloom = [0, 0]
    buckets_g = [0] * 2
    ordered = []
    for index, (name, addr) in enumerate(exports, start=1):
        digest = gnu_hash(name)
        bloom[digest % bloom_size] |= 1 << (digest % 64)
        bloom[digest % bloom_size] |= 1 << ((digest >> bloom_shift) % 64)
        ordered.append((digest % 2, digest, index, name, addr))
    ordered.sort(key=lambda item: (item[0], item[2]))
    dynsym = bytearray(24)
    str_off = {"": 0}
    dynstr = bytearray(b"\0")
    gnu_chain = []
    by_bucket = {0: [], 1: []}
    for _bucket, digest, _index, name, addr in ordered:
        by_bucket[_bucket].append((digest, name, addr))
    for bucket in (0, 1):
        items = by_bucket[bucket]
        if items:
            buckets_g[bucket] = len(dynsym) // 24
        for position, (digest, name, addr) in enumerate(items):
            str_off[name] = len(dynstr)
            dynstr += name.encode() + b"\0"
            dynsym.extend(struct.pack("<IBBHQQ", str_off[name], (1 << 4) | 2, 0, 1, addr, 0))
            last = position == len(items) - 1
            gnu_chain.append(digest | 1 if last else digest & ~1)
    soname_off = len(dynstr)
    dynstr += b"libretrohub_emu.so\0"
    gnu = struct.pack("<IIII", 2, 1, bloom_size, bloom_shift)
    gnu += struct.pack("<QQ", bloom[0], bloom[1])
    gnu += struct.pack("<II", *buckets_g)
    gnu += struct.pack("<" + "I" * len(gnu_chain), *gnu_chain)

    # SysV hash has to follow the final dynsym order.
    names = []
    for index in range(1, len(dynsym) // 24):
        name_at = struct.unpack_from("<I", dynsym, index * 24)[0]
        names.append(cstr(dynstr, name_at))
    buckets = [0]
    chains = [0] * (len(names) + 1)
    for index, name in enumerate(names, start=1):
        bucket = sysv_hash(name) % 1
        chains[index] = buckets[bucket]
        buckets[bucket] = index
    sysv = struct.pack("<II", 1, len(names) + 1)
    sysv += struct.pack("<I", buckets[0])
    sysv += struct.pack("<" + "I" * len(chains), *chains)

    pieces_start = align(ro_addr + len(ro_bytes), 8)
    layout = pieces_start
    hash_addr = layout
    layout += len(sysv)
    layout = align(layout, 8)
    gnu_addr = layout
    layout += len(gnu)
    layout = align(layout, 8)
    sym_addr = layout
    layout += len(dynsym)
    str_addr = layout
    layout += len(dynstr)
    layout = align(layout, 8)
    dynamic_addr = layout
    dynamic = bytearray()

    def dyn(tag, value):
        dynamic.extend(struct.pack("<qQ", tag, value))

    dyn(4, hash_addr)  # DT_HASH
    dyn(5, str_addr)  # DT_STRTAB
    dyn(6, sym_addr)  # DT_SYMTAB
    dyn(10, str_addr + soname_off)  # DT_SONAME
    dyn(11, len(dynstr))  # DT_STRSZ
    dyn(12, 24)  # DT_SYMENT
    dyn(0x6FFFFEF5, gnu_addr)  # DT_GNU_HASH
    dyn(0, 0)
    layout += len(dynamic)
    file_size = layout
    image = bytearray(file_size)
    image[text_addr : text_addr + len(text_bytes)] = text_bytes
    image[ro_addr : ro_addr + len(ro_bytes)] = ro_bytes
    image[hash_addr : hash_addr + len(sysv)] = sysv
    image[gnu_addr : gnu_addr + len(gnu)] = gnu
    image[sym_addr : sym_addr + len(dynsym)] = dynsym
    image[str_addr : str_addr + len(dynstr)] = dynstr
    image[dynamic_addr : dynamic_addr + len(dynamic)] = dynamic

    def phdr(kind, flags, off, vaddr, filesz, memsz, alignment):
        return struct.pack("<IIQQQQQQ", kind, flags, off, vaddr, vaddr, filesz, memsz, alignment)

    phdrs = b"".join(
        [
            phdr(1, 5, 0, 0, file_size, file_size, PAGE),
            phdr(1, 6, 0, bss_addr, 0, bss["size"], PAGE),
            phdr(2, 6, dynamic_addr, dynamic_addr, len(dynamic), len(dynamic), 8),
        ]
    )
    image[64 : 64 + len(phdrs)] = phdrs
    ehdr = struct.pack(
        "<16sHHIQQQIHHHHHH",
        b"\x7fELF\x02\x01\x01" + b"\0" * 9,
        3,
        183,
        1,
        0,
        64,
        0,
        0,
        64,
        56,
        3,
        64,
        0,
        0,
    )
    image[:64] = ehdr
    shstr = b"\0.text\0.rodata\0.bss\0.dynsym\0.dynstr\0.hash\0.gnu.hash\0.dynamic\0.shstrtab\0"
    names = {".text": 1, ".rodata": 7, ".bss": 15, ".dynsym": 20, ".dynstr": 28, ".hash": 36, ".gnu.hash": 42, ".dynamic": 52, ".shstrtab": 61}
    shstr_off = len(image)
    image.extend(shstr)
    shoff = len(image)

    def shdr(name, kind, flags, addr, off, size, link=0, info=0, addralign=1, entsize=0):
        return struct.pack("<IIQQQQIIQQ", names.get(name, 0), kind, flags, addr, off, size, link, info, addralign, entsize)

    image.extend(
        b"".join(
            [
                shdr("", 0, 0, 0, 0, 0),
                shdr(".text", 1, 6, text_addr, text_addr, len(text_bytes), addralign=4),
                shdr(".rodata", 1, 2, ro_addr, ro_addr, len(ro_bytes)),
                shdr(".bss", 8, 3, bss_addr, 0, bss["size"], addralign=16),
                shdr(".dynsym", 11, 2, sym_addr, sym_addr, len(dynsym), link=5, info=1, addralign=8, entsize=24),
                shdr(".dynstr", 3, 2, str_addr, str_addr, len(dynstr)),
                shdr(".hash", 5, 2, hash_addr, hash_addr, len(sysv), link=4, addralign=4, entsize=4),
                shdr(".gnu.hash", 0x6FFFFFF6, 2, gnu_addr, gnu_addr, len(gnu), link=4, addralign=8),
                shdr(".dynamic", 6, 3, dynamic_addr, dynamic_addr, len(dynamic), link=5, addralign=8, entsize=16),
                shdr(".shstrtab", 3, 0, 0, shstr_off, len(shstr)),
            ]
        )
    )
    struct.pack_into("<Q", image, 40, shoff)
    struct.pack_into("<HHH", image, 58, 64, 10, 9)
    verify_strings(image, text_addr, len(text_bytes), ro_addr, len(ro_bytes))
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(image)


def verify_strings(image, text_addr, text_size, ro_addr, ro_size):
    needle = b"Dolphin is not linked into this build.\0"
    ro = image[ro_addr : ro_addr + ro_size]
    if needle not in ro:
        raise SystemExit("the Dolphin status string was not linked")
    target = ro_addr + ro.index(needle)
    found = False
    for offset in range(0, text_size - 4, 4):
        first = struct.unpack_from("<I", image, text_addr + offset)[0]
        second = struct.unpack_from("<I", image, text_addr + offset + 4)[0]
        if (first & 0x9F000000) != 0x90000000 or (second & 0xFFC00000) != 0x91000000:
            continue
        immlo = (first >> 29) & 3
        immhi = (first >> 5) & 0x7FFFF
        imm = (immhi << 2) | immlo
        if imm & 0x100000:
            imm -= 0x200000
        page = ((text_addr + offset) & ~0xFFF) + (imm << 12)
        lo = (second >> 10) & 0xFFF
        if page + lo == target:
            found = True
            break
    if not found:
        raise SystemExit("a linked ADRP/ADD pair does not reach the Dolphin status string")


class CoffObject:
    def __init__(self, data):
        self.data = data
        machine, nsections, _time, symptr, nsymbols, opt, _chars = struct.unpack_from("<HHIIIHH", data, 0)
        if opt:
            raise SystemExit("expected a COFF object without an optional header")
        self.machine = machine
        self.sections = []
        offset = 20
        for _index in range(nsections):
            name, _vsize, _va, raw_size, raw_ptr, rel_ptr, _line, nrel, _nline, chars = struct.unpack_from(
                "<8sIIIIIIHHI", data, offset
            )
            self.sections.append(
                {
                    "name": name.split(b"\0", 1)[0],
                    "raw_size": raw_size,
                    "raw_ptr": raw_ptr,
                    "rel_ptr": rel_ptr,
                    "nrel": nrel,
                    "chars": chars,
                }
            )
            offset += 40
        string_table = symptr + nsymbols * 18
        self.symbols = []
        self.by_index = {}
        index = 0
        while index < nsymbols:
            name, value, section, _typ, storage, aux = struct.unpack_from("<8sIhHBB", data, symptr + index * 18)
            if name[:4] == b"\0\0\0\0":
                name_off = struct.unpack_from("<I", name, 4)[0]
                text = cstr(data, string_table + name_off)
            else:
                text = name.split(b"\0", 1)[0].decode()
            symbol = {"name": text, "value": value, "section": section, "storage": storage, "aux": aux}
            self.symbols.append(symbol)
            self.by_index[index] = symbol
            index += 1 + aux
        for section in self.sections:
            if section["name"].startswith(b"/"):
                name_off = int(section["name"][1:])
                section["name"] = cstr(data, string_table + name_off).encode()

    def blob(self, section):
        if section["raw_size"] == 0:
            return b""
        return self.data[section["raw_ptr"] : section["raw_ptr"] + section["raw_size"]]


def link_pe_file(path: Path, output: Path):
    obj = CoffObject(path.read_bytes())
    # Two-pass: measure rdata including exports, then apply relocations with final RVAs.
    text = next(section for section in obj.sections if section["name"] == b".text")
    bss = next(section for section in obj.sections if section["name"] == b".bss")
    rdata_sections = [section for section in obj.sections if section["name"] == b".rdata"]
    directive = obj.blob(next(section for section in obj.sections if section["name"] == b".drectve")).decode()
    exports = [token.split(":", 1)[1] for token in directive.split() if token.startswith("/EXPORT:")]
    string_size = sum(len(section["raw_size"] and obj.blob(section)) for section in rdata_sections)
    export_names = sorted(set(exports))
    names_blob_len = sum(len(name) + 1 for name in export_names) + len(b"retrohub_emu.dll\0")
    export_fixed = 40 + 4 * len(export_names) + 2 * len(export_names) + 4 * len(export_names) + names_blob_len
    section_align = 0x1000
    file_align = 0x200
    text_rva = section_align
    rdata_rva = text_rva + align(text["raw_size"], section_align)
    bss_rva = rdata_rva + align(string_size + export_fixed, section_align)

    rdata = bytearray()
    rdata_at = {}
    for section in rdata_sections:
        blob = obj.blob(section)
        rdata_at[id(section)] = len(rdata)
        rdata += blob
    section_rva = {}
    for index, section in enumerate(obj.sections, start=1):
        if section["name"] == b".text":
            section_rva[index] = text_rva
        elif section["name"] == b".bss":
            section_rva[index] = bss_rva
        elif section["name"] == b".rdata":
            section_rva[index] = rdata_rva + rdata_at[id(section)]

    def symbol_addr(symbol):
        if symbol["section"] <= 0:
            raise SystemExit(f"undefined symbol {symbol['name']}")
        return section_rva[symbol["section"]] + symbol["value"]

    text_bytes = bytearray(obj.blob(text))
    for offset in range(text["nrel"]):
        place, sym_index, kind = struct.unpack_from("<IIH", obj.data, text["rel_ptr"] + offset * 10)
        target = symbol_addr(obj.by_index[sym_index])
        if obj.machine == 0x8664:
            if kind != 4:
                raise SystemExit(f"unsupported x64 relocation {kind}")
            addend = struct.unpack_from("<i", text_bytes, place)[0]
            struct.pack_into("<i", text_bytes, place, target + addend - (text_rva + place + 4))
        else:
            insn = struct.unpack_from("<I", text_bytes, place)[0]
            place_va = text_rva + place
            if kind == 3:
                existing = insn & 0x3FFFFFF
                if existing & 0x2000000:
                    existing -= 0x4000000
                insn = patch_branch26(insn, place_va, target + (existing << 2))
            elif kind == 4:
                insn = patch_adrp(insn, place_va, target)
            elif kind == 6:
                insn = patch_lo12(insn, target, 0)
            elif kind == 7:
                insn = patch_lo12(insn, target, (insn >> 30) & 3)
            else:
                raise SystemExit(f"unsupported ARM64 relocation {kind}")
            struct.pack_into("<I", text_bytes, place, insn)

    export_rva = rdata_rva + len(rdata)
    directory_size = 40
    functions_rva = export_rva + directory_size
    ordinals_rva = functions_rva + 4 * len(export_names)
    names_rva = ordinals_rva + 2 * len(export_names)
    strings_rva = names_rva + 4 * len(export_names)
    dll_name_rva = strings_rva + sum(len(name) + 1 for name in export_names)
    directory = struct.pack(
        "<IIHHIIIIIII",
        0,
        0,
        0,
        0,
        dll_name_rva,
        1,
        len(export_names),
        len(export_names),
        functions_rva,
        names_rva,
        ordinals_rva,
    )
    functions = b"".join(struct.pack("<I", symbol_addr(next(symbol for symbol in obj.symbols if symbol["name"] == name))) for name in export_names)
    ordinals = b"".join(struct.pack("<H", index) for index in range(len(export_names)))
    name_ptrs = b""
    cursor = strings_rva
    names_blob = b""
    for name in export_names:
        name_ptrs += struct.pack("<I", cursor)
        encoded = name.encode() + b"\0"
        names_blob += encoded
        cursor += len(encoded)
    rdata += directory + functions + ordinals + name_ptrs + names_blob + b"retrohub_emu.dll\0"
    if rdata_rva + align(len(rdata), section_align) != bss_rva:
        raise SystemExit("export directory changed the bss address")

    headers_size = align(0x80 + 4 + 20 + 240 + 40 * 3, file_align)
    text_raw = align(len(text_bytes), file_align)
    rdata_raw = align(len(rdata), file_align)
    text_file = headers_size
    rdata_file = text_file + text_raw
    size_of_image = bss_rva + align(bss["raw_size"], section_align)
    image = bytearray(rdata_file + rdata_raw)
    image[text_file : text_file + len(text_bytes)] = text_bytes
    image[rdata_file : rdata_file + len(rdata)] = rdata

    dos = bytearray(0x80)
    dos[:2] = b"MZ"
    struct.pack_into("<I", dos, 0x3C, 0x80)
    image[: len(dos)] = dos
    pe = 0x80
    image[pe : pe + 4] = b"PE\0\0"
    characteristics = 0x2003 | 0x0020
    struct.pack_into("<HHIIIHH", image, pe + 4, obj.machine, 3, 0, 0, 0, 240, characteristics)
    opt = pe + 24
    struct.pack_into(
        "<HBBIIIIIQIIHHHHHHIIIIHHQQQQII",
        image,
        opt,
        0x20B,
        14,
        0,
        align(len(text_bytes), file_align),
        align(len(rdata), file_align),
        bss["raw_size"],
        0,
        text_rva,
        0x180000000,
        section_align,
        file_align,
        6,
        0,
        0,
        0,
        6,
        0,
        0,
        size_of_image,
        headers_size,
        0,
        3,
        0x0100,
        0x100000,
        0x1000,
        0x100000,
        0x1000,
        0,
        16,
    )
    # Data directory 0 is the export table. The pack above ended at NumberOfRvaAndSizes.
    # Optional header standard+windows fields are 112 bytes, so directories start at opt+112.
    struct.pack_into("<II", image, opt + 112, export_rva, 40 + 4 * len(export_names) + 2 * len(export_names) + 4 * len(export_names) + sum(len(name) + 1 for name in export_names) + len(b"retrohub_emu.dll\0"))
    section_table = opt + 240
    sections = [
        (b".text", len(text_bytes), text_rva, text_raw, text_file, 0x60000020),
        (b".rdata", len(rdata), rdata_rva, rdata_raw, rdata_file, 0x40000040),
        (b".bss", bss["raw_size"], bss_rva, 0, 0, 0xC0000080),
    ]
    for index, (name, virtual, rva, raw, raw_ptr, chars) in enumerate(sections):
        struct.pack_into("<8sIIIIIIHHI", image, section_table + index * 40, name, virtual, rva, raw, raw_ptr, 0, 0, 0, 0, chars)
    needle = b"Dolphin is not linked into this build.\0"
    if needle not in rdata:
        raise SystemExit("the Dolphin status string was not linked")
    if obj.machine == 0xAA64:
        text_file_addr = text_rva
        ro_file_addr = rdata_rva + rdata.index(needle)
        found = False
        for offset in range(0, len(text_bytes) - 4, 4):
            first = struct.unpack_from("<I", text_bytes, offset)[0]
            second = struct.unpack_from("<I", text_bytes, offset + 4)[0]
            if (first & 0x9F000000) != 0x90000000 or (second & 0xFFC00000) != 0x91000000:
                continue
            immlo = (first >> 29) & 3
            immhi = (first >> 5) & 0x7FFFF
            imm = (immhi << 2) | immlo
            if imm & 0x100000:
                imm -= 0x200000
            page = ((text_file_addr + offset) & ~0xFFF) + (imm << 12)
            lo = (second >> 10) & 0xFFF
            if page + lo == ro_file_addr:
                found = True
                break
        if not found:
            raise SystemExit("a linked ADRP/ADD pair does not reach the Dolphin status string")
    else:
        string_rva = rdata_rva + rdata.index(needle)
        found = False
        blob = text_bytes
        for offset in range(len(blob) - 6):
            if blob[offset] not in (0x48, 0x4C) or blob[offset + 1] != 0x8D:
                continue
            disp = struct.unpack_from("<i", blob, offset + 3)[0]
            if text_rva + offset + 7 + disp == string_rva:
                found = True
                break
        if not found:
            raise SystemExit("a linked RIP-relative load does not reach the Dolphin status string")
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(image)


def main():
    if len(sys.argv) != 4:
        raise SystemExit("usage: link_shared.py elf|pe input output")
    kind, source, dest = sys.argv[1:]
    data = Path(source).read_bytes()
    if kind == "elf":
        link_elf(ElfObject(data), Path(dest))
    elif kind == "pe":
        link_pe_file(Path(source), Path(dest))
    else:
        raise SystemExit("kind must be elf or pe")


if __name__ == "__main__":
    main()
