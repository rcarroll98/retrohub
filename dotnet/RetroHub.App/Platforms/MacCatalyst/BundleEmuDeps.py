#!/usr/bin/env python3
"""Point the bundled emulator dylib at copies beside it.

Sandboxed Mac Catalyst cannot dlopen /opt/homebrew. The Mac build copies
libretrohub_emu.dylib into Contents/MonoBundle without rewriting those
absolute dependency paths. This copies the neighboring libraries and
rewrites install names to @loader_path, matching the earlier probe.
"""

import filecmp
import os
import shutil
import subprocess
import sys


def main() -> None:
    if len(sys.argv) != 3:
        sys.exit("usage: BundleEmuDeps.py <macos-build-dir> <MonoBundle>")
    src_dir = os.path.abspath(sys.argv[1])
    bundle_dir = os.path.abspath(sys.argv[2])
    main_name = "libretrohub_emu.dylib"
    src_main = os.path.join(src_dir, main_name)
    dst_main = os.path.join(bundle_dir, main_name)
    if not os.path.isdir(os.path.dirname(bundle_dir)):
        sys.exit(f"app Contents directory is missing: {bundle_dir}")
    os.makedirs(bundle_dir, exist_ok=True)
    if not os.path.isfile(src_main):
        sys.exit(f"missing {src_main}")
    if not os.path.isfile(dst_main) or os.path.getmtime(src_main) >= os.path.getmtime(dst_main):
        install_file(src_main, dst_main)

    for name in sorted(os.listdir(src_dir)):
        if not name.endswith(".dylib") or name == main_name:
            continue
        src = os.path.join(src_dir, name)
        if os.path.isfile(src) and not os.path.islink(src):
            install_file(src, os.path.join(bundle_dir, name))

    copy_ps2_resources(src_dir, bundle_dir)

    pending = True
    passes = 0
    while pending and passes < 8:
        pending = False
        passes += 1
        names = [name for name in os.listdir(bundle_dir) if name.endswith(".dylib")]
        for name in names:
            path = os.path.join(bundle_dir, name)
            if not os.path.isfile(path) or os.path.islink(path):
                continue
            _, deps = load_commands(path)
            for dep in deps:
                if dep.startswith("@loader_path/") or dep.startswith("/usr/lib/") or dep.startswith("/System/"):
                    continue
                base = os.path.basename(dep)
                if not base.endswith(".dylib"):
                    continue
                dest = os.path.join(bundle_dir, base)
                if not os.path.isfile(dest):
                    origin = dep if os.path.isfile(dep) else os.path.join(src_dir, base)
                    if not os.path.isfile(origin):
                        if is_homebrew(dep) or dep.startswith("@rpath/"):
                            sys.exit(f"{name} needs {dep}, which is not on disk")
                        continue
                    install_file(origin, dest)
                    pending = True
                if is_homebrew(dep) or dep.startswith("/") or dep.startswith("@rpath/"):
                    retarget(path, dep, f"@loader_path/{base}")

    bad = []
    for name in sorted(os.listdir(bundle_dir)):
        if not name.endswith(".dylib"):
            continue
        path = os.path.join(bundle_dir, name)
        if not os.path.isfile(path) or os.path.islink(path):
            continue
        owned = name == main_name or os.path.isfile(os.path.join(src_dir, name))
        if not owned:
            continue
        _, deps = load_commands(path)
        homebrew = [dep for dep in deps if is_homebrew(dep)]
        if homebrew:
            bad.append(f"{name}: {', '.join(homebrew)}")
    if bad:
        sys.exit("Homebrew install names remain:\n" + "\n".join(bad))
    if not os.path.isfile(dst_main):
        sys.exit(f"missing {dst_main}")
    copy_dolphin_sys(src_dir, bundle_dir)
    copy_ppsspp_assets(src_dir, bundle_dir)
    print(f"emulator library: {dst_main}")


def vendor_data(src_dir: str, *parts: str) -> str:
    root = os.path.abspath(os.path.join(src_dir, "..", "..", ".."))
    for base in ("retro/third_party", "third_party"):
        candidate = os.path.join(root, base, *parts)
        if os.path.isdir(candidate):
            return candidate
    return ""


def copy_changed(source: str, destination: str) -> str:
    if not os.path.isfile(destination) or not filecmp.cmp(source, destination, shallow=False):
        shutil.copy2(source, destination)
    return destination


def copy_ps2_resources(src_dir: str, bundle_dir: str) -> None:
    staged = os.path.join(src_dir, "resources")
    resources = staged if os.path.isdir(staged) else vendor_data(src_dir, "armsx2", "bin", "resources")
    destination = os.path.join(bundle_dir, "resources")
    if resources:
        shutil.copytree(resources, destination, dirs_exist_ok=True, copy_function=copy_changed)
    if resources == staged and not os.path.isfile(os.path.join(staged, "GameIndex.yaml")):
        index_dir = vendor_data(src_dir, "armsx2", "bin", "resources")
        if index_dir:
            copy_changed(os.path.join(index_dir, "GameIndex.yaml"), os.path.join(destination, "GameIndex.yaml"))


def copy_ppsspp_assets(src_dir: str, bundle_dir: str) -> None:
    """The compatibility INI can change independently of the UI texture atlas."""
    staged = os.path.join(src_dir, "assets")
    source = staged if os.path.isfile(os.path.join(staged, "compat.ini")) else vendor_data(src_dir, "ppsspp", "assets")
    if source and os.path.isfile(os.path.join(source, "ppge_atlas.zim")):
        shutil.copytree(source, os.path.join(bundle_dir, "assets"), dirs_exist_ok=True, copy_function=copy_changed)


def copy_dolphin_sys(src_dir: str, bundle_dir: str) -> None:
    """Dolphin looks up Sys as <app bundle>/Contents/Resources/Sys."""
    src_sys = os.path.join(src_dir, "Sys")
    if not os.path.isdir(src_sys):
        src_sys = vendor_data(src_dir, "dolphin", "Data", "Sys")
    if not os.path.isdir(src_sys):
        return
    contents = os.path.dirname(bundle_dir)
    dst_sys = os.path.join(contents, "Resources", "Sys")
    os.makedirs(os.path.dirname(dst_sys), exist_ok=True)
    if os.path.isdir(dst_sys):
        shutil.rmtree(dst_sys)
    # Graphic mod folders include apostrophes. The Catalyst codesign target
    # feeds those paths into an MSBuild condition and then fails to parse it.
    shutil.copytree(src_sys, dst_sys, ignore=_ignore_sys)


def _ignore_sys(dirpath: str, names: list[str]) -> list[str]:
    skipped = []
    if os.path.basename(dirpath) == "Load" and "GraphicMods" in names:
        skipped.append("GraphicMods")
    for name in names:
        if any(mark in name for mark in ("'", "$", "%")):
            skipped.append(name)
    return skipped


def is_homebrew(path: str) -> bool:
    return path.startswith("/opt/homebrew/") or path.startswith("/usr/local/")


def load_commands(path: str) -> tuple[str, list[str]]:
    out = subprocess.check_output(["otool", "-L", path], text=True)
    lines = []
    for line in out.splitlines()[1:]:
        line = line.strip()
        if not line:
            continue
        lines.append(line.split(" (", 1)[0])
    if not lines:
        sys.exit(f"otool -L returned no install names for {path}")
    return lines[0], lines[1:]


def retarget(path: str, old: str, new: str) -> None:
    os.chmod(path, 0o755)
    result = subprocess.run(
        ["install_name_tool", "-change", old, new, path],
        capture_output=True,
        text=True,
    )
    if result.returncode == 0:
        return
    subprocess.run(["codesign", "--remove-signature", path], check=False, capture_output=True)
    again = subprocess.run(
        ["install_name_tool", "-change", old, new, path],
        capture_output=True,
        text=True,
    )
    if again.returncode != 0:
        sys.exit(again.stderr.strip() or result.stderr.strip() or f"install_name_tool failed for {path}")


def strip_quarantine(path: str) -> None:
    subprocess.run(["xattr", "-d", "com.apple.quarantine", path], capture_output=True)


def install_file(src: str, dest: str) -> None:
    """Replace dest by rename so a running process keeps the inode it mapped."""
    parent = os.path.dirname(dest)
    os.makedirs(parent, exist_ok=True)
    temporary = os.path.join(parent, "." + os.path.basename(dest) + ".incoming")
    shutil.copy2(src, temporary)
    os.chmod(temporary, 0o755)
    os.replace(temporary, dest)
    strip_quarantine(dest)


if __name__ == "__main__":
    main()
