param([int]$Jobs = 8, [string]$Sdk, [string]$Ndk, [string]$Java)
$ErrorActionPreference = 'Stop'
& python (Join-Path $PSScriptRoot 'tools/prepare_settings.py')
if ($LASTEXITCODE -ne 0) { throw 'Native settings preparation failed.' }
$nativeRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $nativeRoot
if (!$Sdk) { $Sdk = Join-Path $nativeRoot 'build/android-sdk' }
if (!$Ndk) { $Ndk = Join-Path $nativeRoot 'build/android-tools/ndk-extracted/android-ndk-r29' }
if (!$Java) { $Java = 'C:/Program Files/Microsoft/jdk-21.0.13.21-hotspot' }
$toolchain = Join-Path $Ndk 'build/cmake/android.toolchain.cmake'
foreach ($required in @($toolchain, (Join-Path $Sdk 'platforms/android-36/android.jar'), (Join-Path $Java 'bin/java.exe'))) {
    if (!(Test-Path -LiteralPath $required)) { throw "Missing Android prerequisite: $required" }
}
function Invoke-CMake([Parameter(ValueFromRemainingArguments=$true)][string[]]$Arguments) {
    & cmake @Arguments
    if ($LASTEXITCODE -ne 0) { throw 'Android native build failed.' }
}
$common = @('-G','Ninja', "-DCMAKE_TOOLCHAIN_FILE=$toolchain", '-DANDROID_ABI=arm64-v8a',
    '-DANDROID_PLATFORM=android-26', '-DANDROID_STL=c++_shared', '-DCMAKE_BUILD_TYPE=Release', '-DENABLE_TESTS=OFF')
$env:PATH = 'C:/Program Files/Git/usr/bin;' + $env:PATH
& "$nativeRoot/prepare-ppsspp-android.ps1"
Invoke-CMake (@('-S',"$repoRoot/retro/third_party/ppsspp",'-B',"$nativeRoot/build/ppsspp-android") + $common + @(
    '-DANDROID_PLATFORM=android-28','-DCMAKE_POSITION_INDEPENDENT_CODE=ON','-DHEADLESS=OFF','-DUNITTEST=OFF',
    '-DATLAS_TOOL=OFF','-DHEADLESS_CROSS=ON','-DUSE_FFMPEG=ON','-DUSE_DISCORD=OFF','-DUSE_MINIUPNPC=OFF',
    '-DOPENXR=OFF','-DUSE_CCACHE=OFF',"-DCMAKE_PROJECT_INCLUDE=$nativeRoot/cmake/ppsspp_runtime_android.cmake"))
Invoke-CMake @('--build',"$nativeRoot/build/ppsspp-android",'--target','ppsspp_runtime','--parallel',"$Jobs")
Invoke-CMake (@('-S',"$repoRoot/retro/third_party/hakux/native",'-B',"$nativeRoot/build/hakux-android") + $common + @(
    '-DANDROID_PLATFORM=android-28','-DHAKUX_LTO=OFF','-DCMAKE_POSITION_INDEPENDENT_CODE=ON',
    "-DNC_DEPS=$nativeRoot/build/hakux-deps", "-DCMAKE_PROJECT_INCLUDE=$nativeRoot/cmake/hakux_runtime_android.cmake"))
Invoke-CMake @('--build',"$nativeRoot/build/hakux-android",'--target','hakux_runtime','--parallel',"$Jobs")
Invoke-CMake (@('-S',"$repoRoot/retro/third_party/dolphin",'-B',"$nativeRoot/build/dolphin-android") + $common + @(
    '-DENABLE_QT=OFF','-DENABLE_NOGUI=OFF','-DENABLE_ANALYTICS=OFF','-DUSE_DISCORD_PRESENCE=OFF',
    '-DENABLE_AUTOUPDATE=OFF','-DENABLE_CUBEB=OFF','-DENABLE_PULSEAUDIO=OFF','-DENABLE_ALSA=OFF',
    '-DENABLE_SDL=OFF','-DENABLE_EVDEV=OFF','-DUSE_MGBA=OFF','-DUSE_UPNP=OFF','-DUSE_RETRO_ACHIEVEMENTS=OFF',
    "-DCMAKE_PROJECT_INCLUDE=$nativeRoot/cmake/dolphin_runtime_android.cmake"))
Invoke-CMake @('--build',"$nativeRoot/build/dolphin-android",'--target','dolphin_runtime','--parallel',"$Jobs")
Invoke-CMake (@('-S',"$repoRoot/retro/third_party/armsx2/platforms/android/app/src/main/cpp",'-B',"$nativeRoot/build/ps2-android") + $common + @(
    '-DBUNDLE_EMOJI_FONT=OFF','-DUSE_VULKAN=OFF','-DUSE_OPENGL=ON','-DLTO_PCSX2_CORE=OFF',"-DRETROHUB_NATIVE_DIR=$nativeRoot"))
Invoke-CMake @('--build',"$nativeRoot/build/ps2-android",'--target','retrohub_emu','--parallel',"$Jobs")
$destination = "$repoRoot/dotnet/RetroHub.App/Platforms/Android/libs/arm64-v8a"
New-Item -ItemType Directory -Force $destination | Out-Null
foreach ($library in @('libretrohub_emu.so','libdolphin_runtime.so','libhakux_runtime.so','libppsspp_runtime.so')) {
    Copy-Item -LiteralPath "$nativeRoot/build/android-arm64/$library" -Destination $destination -Force
}
Copy-Item -LiteralPath "$Ndk/toolchains/llvm/prebuilt/windows-x86_64/sysroot/usr/lib/aarch64-linux-android/libc++_shared.so" -Destination $destination -Force
foreach ($library in @('libretrohub_emu.so','libdolphin_runtime.so','libhakux_runtime.so','libppsspp_runtime.so','libc++_shared.so')) {
    & "$Ndk/toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-strip.exe" --strip-unneeded "$destination/$library"
    if ($LASTEXITCODE -ne 0) { throw "Could not strip Android library: $library" }
}
& dotnet build "$repoRoot/dotnet/RetroHub.App/RetroHub.App.csproj" -f net10.0-android -p:RetroHubIncludeAndroid=true `
    "-p:AndroidSdkDirectory=$Sdk" "-p:JavaSdkDirectory=$Java" -p:RuntimeIdentifier=android-arm64
if ($LASTEXITCODE -ne 0) { throw 'Android APK build failed.' }
& python "$nativeRoot/verify-android.py" "$repoRoot/dotnet/RetroHub.App/bin/Debug/net10.0-android/android-arm64/local.retrohub.app-Signed.apk" `
    --readelf "$Ndk/toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-readelf.exe"
if ($LASTEXITCODE -ne 0) { throw 'Android APK validation failed.' }
& "$Java/bin/java.exe" -jar "$Sdk/build-tools/36.0.0/lib/apksigner.jar" verify `
    "$repoRoot/dotnet/RetroHub.App/bin/Debug/net10.0-android/android-arm64/local.retrohub.app-Signed.apk"
if ($LASTEXITCODE -ne 0) { throw 'Android APK signature verification failed.' }
