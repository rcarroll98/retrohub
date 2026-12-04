"""Stage the in-process PS2 runtime, its MinGW dependencies and data files."""
from pathlib import Path
import os
import re
import shutil
import subprocess

native = Path(__file__).resolve().parent
repo = native.parent
runtime = native / "build/windows-x64/pcsx2/pcsx2_runtime.dll"
destination = repo / "dotnet/RetroHub.App/Platforms/Windows/libs/x64/pcsx2"
mingw = Path("C:/msys64/ucrt64/bin")
system = Path(os.environ.get("WINDIR", "C:/Windows")) / "System32"
if not runtime.is_file():
    raise SystemExit(f"Missing compiled runtime: {runtime}")
destination.mkdir(parents=True, exist_ok=True)
queue = [runtime]
visited = set()
while queue:
    file = queue.pop()
    name = file.name.lower()
    if name in visited:
        continue
    visited.add(name)
    shutil.copy2(file, destination / file.name)
    if file.resolve() != (runtime.parent / file.name).resolve():
        shutil.copy2(file, runtime.parent / file.name)
    result = subprocess.run([str(mingw / "objdump.exe"), "-p", str(file)],
                            capture_output=True, text=True, check=True)
    for dependency in re.findall(r"DLL Name:\s*(\S+)", result.stdout):
        if dependency.lower().startswith(("api-ms-", "ext-ms-")) or (system / dependency).is_file():
            continue
        candidates = [runtime.parent / dependency, mingw / dependency]
        found = next((path for path in candidates if path.is_file()), None)
        if found is None:
            raise SystemExit(f"Unresolved dependency of {file.name}: {dependency}")
        queue.append(found)
resources = repo / "retro/third_party/armsx2/bin/resources"
if not (resources / "fonts/Roboto-Regular.ttf").is_file():
    raise SystemExit(f"Missing PS2 resources: {resources}")
shutil.copytree(resources, destination / "resources", dirs_exist_ok=True)
shutil.copytree(resources, runtime.parent / "resources", dirs_exist_ok=True)
print(f"Staged PS2 runtime, {len(visited) - 1} dependency DLLs and resources in {destination}")
