# Building RetroLink

Install the .NET SDK specified by `dotnet/global.json`. Shared logic tests need
no ROMs, firmware, or native emulator binaries:

```sh
dotnet test dotnet/RetroHub.Sync.Tests/RetroHub.Sync.Tests.csproj --filter "FullyQualifiedName!~EmulatorNativeTests&FullyQualifiedName!~HostProofTests"
```

## Native dependencies

The excluded native/host tests currently assume a Mac-style `cc` compiler and SDL
host setup. An unfiltered Windows run has eight failures from that setup; the
filtered shared suite passed 350 tests on this publishing snapshot.

```sh
python native/tools/fetch-emulator-sources.py
```

This checks out the revisions in `native/patches/sources.json`, initializes their
submodules, and applies the integration patches. The default destination is the
ignored `retro/third_party` dependency workspace, matching the current native
build scripts. Existing directories are preserved, not overwritten.

Native builds require CMake, Ninja, Git, Python, and platform C/C++ toolchains.
Some scripts have local toolchain defaults; supply their parameters or adjust
paths for your machine. A clean clone is source, not a ready-to-run game bundle.

Windows scripts are `native/build-pcsx2-windows.ps1`,
`native/build-ppsspp-windows.ps1`, `native/build-dolphin-windows.ps1`, and
`native/build-main-windows.ps1`. See `native/XEMU_WINDOWS.md` for xemu setup.
`native/build-android.ps1` accepts `-Sdk`, `-Ndk`, and `-Java` paths.
The Mac host proof is in `runtime/host`.

## Windows

Install the MAUI Windows build dependencies and build the native DLLs into
`dotnet/RetroHub.App/Platforms/Windows/libs/x64` before gameplay testing.

```powershell
dotnet build dotnet/RetroHub.App/RetroHub.App.csproj -f net10.0-windows10.0.19041.0 -r win-x64 -c Release
```

See `WINDOWS_INSTALLER.md` for installer and background-sync setup.

## Android ARM64

Install the Android SDK/NDK, a suitable Java SDK, and the MAUI Android workload.
Build native libraries using `native/build-android.ps1` before the APK.

```powershell
dotnet workload install maui-android
dotnet build dotnet/RetroHub.App/RetroHub.App.csproj -f net10.0-android -r android-arm64 -c Debug -p:RetroHubIncludeAndroid=true
adb install -r dotnet/RetroHub.App/bin/Debug/net10.0-android/android-arm64/local.retrohub.app-Signed.apk
```

Set `AndroidSdkDirectory` and `JavaSdkDirectory` when they are not detected
automatically. `install -r` updates the app without clearing its data.

## Optional Wii U core

Build the pinned Cemu libretro target with `ENABLE_LIBRETRO=ON` and
`ENABLE_VULKAN=ON` using its vcpkg dependencies. The Android build uses
`arm64-v8a`, API level 28, and `c++_static`. Build `native/libretro` with the
same platform toolchain. Its Vulkan headers come from the pinned Flycast
checkout and its libretro headers come from SwanStation.

Place `cemu_libretro.dll` and `retrohub_libretro.dll` in
`dotnet/RetroHub.App/Platforms/Windows/libs/x64/libretro` for Windows x64.
Place `libcemu_libretro.so` and `libretrohub_libretro.so` in
`dotnet/RetroHub.App/Platforms/Android/libs/arm64-v8a` for Android ARM64.
Point RetroLink's Wii U game folder at a local `.wua` or other supported dump.
Android starts Wii U games in fullscreen and supports both landscape
orientations. **Switch Wii U display** in the
in-game options opens the GamePad screen for titles with touch controls.
Tap the phone screen to use it and choose the same action to return to the TV
picture. Close and reopen RetroLink before switching to another Wii U game
or changing the Wii U system folder in the same Android app session.

## Mac Catalyst

On a Mac, install Xcode, the matching MAUI workload, and native runtime libraries
for the Mac's architecture:

```sh
dotnet workload install maui-maccatalyst
dotnet build dotnet/RetroHub.App/RetroHub.App.csproj -t:Run -f net10.0-maccatalyst
```

The project owner has confirmed that RetroLink works on Mac. Mac Catalyst builds
and runtime checks still require a Mac; they cannot be performed from Windows.

## Linux / Steam Deck

The project owner has confirmed a working Steam Deck version. That Linux version
is maintained separately and is not included in this MAUI checkout, which has no
native Linux target. Use the Steam Deck version's build instructions; copying
this MAUI source does not create a Linux executable.

## Optional GitHub Actions

The shared-test workflow template is in docs/ci/shared-tests.yml. To enable it,
copy it into .github/workflows/shared-tests.yml using a GitHub sign-in with
workflow permission. The initial public source upload does not enable Actions.

