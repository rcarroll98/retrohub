"""Pack Cemu's unmodified default profiles with case-insensitive title IDs normalized for Android."""
import argparse
import re
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Cemu checkout's bin/gameProfiles/default directory")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    entries = {}
    for path in args.source.glob("*.ini"):
        name = path.name.lower()
        if not re.fullmatch(r"[0-9a-f]{16}\.ini", name) or name in entries:
            raise ValueError(f"Unexpected or duplicate Cemu profile: {path.name}")
        entries[name] = path.read_bytes()
    if not entries:
        raise ValueError("No default game profiles found")
    with ZipFile(args.output, "w") as archive:
        for name, data in sorted(entries.items()):
            entry = ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, data, compress_type=ZIP_DEFLATED)
    print(f"Packed {len(entries)} Cemu profiles")


if __name__ == "__main__":
    main()
