param([int]$Jobs = 8)
$ErrorActionPreference = 'Stop'
$nativeRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $nativeRoot
$sourceRoot = Join-Path $repoRoot 'retro/third_party/armsx2'
$buildRoot = Join-Path $nativeRoot 'build/pcsx2-windows'
$toolRoot = 'C:/msys64/ucrt64/bin'
& cmake -S $sourceRoot -B $buildRoot -G Ninja `
    "-DCMAKE_MAKE_PROGRAM=$toolRoot/ninja.exe" `
    "-DCMAKE_C_COMPILER=$toolRoot/gcc.exe" `
    "-DCMAKE_CXX_COMPILER=$toolRoot/g++.exe" `
    -DCMAKE_BUILD_TYPE=Release -DCMAKE_PREFIX_PATH=C:/msys64/ucrt64 `
    -DENABLE_QT_UI=OFF -DENABLE_TESTS=OFF -DENABLE_GSRUNNER=OFF `
    -DENABLE_EERUNNER=OFF -DENABLE_VURUNNER=OFF -DUSE_VULKAN=OFF `
    -DUSE_OPENGL=ON -DBUNDLE_EMOJI_FONT=OFF -DUSE_VTUNE=OFF -DLTO_PCSX2_CORE=OFF `
    "-DCMAKE_PROJECT_INCLUDE=$nativeRoot/cmake/pcsx2_runtime_windows.cmake"
if ($LASTEXITCODE -ne 0) { throw 'PS2 configuration failed.' }
& cmake --build $buildRoot --target pcsx2_runtime --parallel $Jobs
if ($LASTEXITCODE -ne 0) { throw 'PS2 compilation failed.' }
& python (Join-Path $nativeRoot 'bundle_pcsx2_windows.py')
if ($LASTEXITCODE -ne 0) { throw 'PS2 dependency staging failed.' }
Write-Output 'PS2 runtime and resources are staged. Rebuild RetroHub to deploy them.'
