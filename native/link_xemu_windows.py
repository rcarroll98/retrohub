"""Relink a configured Windows xemu executable as RetroHub's embedded DLL.

Run ninja with -d keeprsp first, so the executable's response file is retained.
Uses the same objects and dependencies rather than maintaining a second link list.
"""
import argparse
from pathlib import Path
import shlex
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('build_dir', type=Path)
    parser.add_argument('--compiler', default='c++')
    args = parser.parse_args()
    build = args.build_dir.resolve()
    response = build / 'qemu-system-i386.exe.rsp'
    words = shlex.split(response.read_text())
    index = words.index('-o')
    if words[index + 1] != 'qemu-system-i386.exe':
        raise ValueError('Unexpected executable output in xemu response file')
    words[index + 1] = 'xemu_runtime.dll'
    words = [word for word in words if word not in ('-mconsole', '-mwindows')]
    jump_source = Path(__file__).resolve().parent / 'src' / 'xemu_longjmp_win64.S'
    jump_object = build / 'xemu_longjmp_win64.o'
    subprocess.run([args.compiler, '-m64', '-c', str(jump_source), '-o',
                    str(jump_object)], check=True)
    words.insert(0, jump_object.as_posix())
    exports = Path(__file__).resolve().parent / 'src' / 'xemu_runtime.def'
    words += ['-shared', exports.as_posix(), '-Wl,--out-implib,libxemu_runtime.dll.a', '-liphlpapi', '-lcrypt32']
    dll_response = build / 'xemu_runtime.dll.rsp'
    # GCC response files accept quoted arguments; use forward-slash paths.
    dll_response.write_text('\n'.join('"' + word.replace('\\', '\\\\').replace('"', '\\"') + '"' for word in words))
    subprocess.run([args.compiler, '-m64', '@' + dll_response.name], cwd=build, check=True)


if __name__ == '__main__':
    main()
