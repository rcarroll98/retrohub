#!/bin/sh
set -eu
root=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
mkdir -p "$root/build/android-arm64" "$root/build/windows-x64" "$root/build/windows-arm64" "$root/build/macos"

cc -dynamiclib -fPIC -fno-stack-protector -Wall -Wextra -Werror \
  -I "$root/include" -DRH_EMU_BUILD \
  -o "$root/build/libretrohub_emu.dylib" \
  "$root/src/retrohub_emu.c"

cmake -S "$root" -B "$root/build/macos" -DCMAKE_BUILD_TYPE=Release
cmake --build "$root/build/macos" --target retrohub_emu

compile_object() {
  # shellcheck disable=SC2086
  clang -target "$1" -c -ffreestanding -fno-stack-protector -fno-builtin \
    -Wall -Wextra -Werror \
    -I "$root/include" -DRH_EMU_BUILD -DRH_FREESTANDING \
    $3 \
    -o "$2" "$root/src/retrohub_emu.c"
}

compile_object aarch64-linux-android21 "$root/build/android-arm64/retrohub_emu.o" -fPIC
python3 "$root/link_shared.py" elf "$root/build/android-arm64/retrohub_emu.o" "$root/build/android-arm64/libretrohub_emu.so"
compile_object x86_64-pc-windows-msvc "$root/build/windows-x64/retrohub_emu.obj" ""
python3 "$root/link_shared.py" pe "$root/build/windows-x64/retrohub_emu.obj" "$root/build/windows-x64/retrohub_emu.dll"
compile_object aarch64-pc-windows-msvc "$root/build/windows-arm64/retrohub_emu.obj" ""
python3 "$root/link_shared.py" pe "$root/build/windows-arm64/retrohub_emu.obj" "$root/build/windows-arm64/retrohub_emu.dll"

app="$root/../dotnet/RetroHub.App"
mkdir -p "$app/Platforms/Android/libs/arm64-v8a" \
  "$app/Platforms/Windows/libs/x64" \
  "$app/Platforms/Windows/libs/arm64"
cp "$root/build/android-arm64/libretrohub_emu.so" "$app/Platforms/Android/libs/arm64-v8a/libretrohub_emu.so"
cp "$root/build/windows-x64/retrohub_emu.dll" "$app/Platforms/Windows/libs/x64/retrohub_emu.dll"
cp "$root/build/windows-arm64/retrohub_emu.dll" "$app/Platforms/Windows/libs/arm64/retrohub_emu.dll"
