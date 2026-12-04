param([int]$Jobs = 8)
$ErrorActionPreference = 'Stop'
& python (Join-Path $PSScriptRoot 'tools/generate_dolphin_settings.py')
if ($LASTEXITCODE -ne 0) { throw 'Dolphin settings generation failed.' }
$nativeRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $nativeRoot
$sourceRoot = Join-Path $repoRoot 'retro/third_party/dolphin'
if (-not (Test-Path (Join-Path $sourceRoot 'Source/Core/Core/State.cpp'))) {
    throw "Dolphin sources are missing: $sourceRoot"
}
$buildRoot = Join-Path $nativeRoot 'build/dolphin-windows'
$toolRoot = 'C:/msys64/ucrt64/bin'
foreach ($tool in @('gcc.exe', 'g++.exe', 'ninja.exe')) {
    if (-not (Test-Path (Join-Path $toolRoot $tool))) { throw "Missing build tool: $tool" }
}
& cmake -S $sourceRoot -B $buildRoot -G Ninja `
    "-DCMAKE_MAKE_PROGRAM=$toolRoot/ninja.exe" `
    "-DCMAKE_C_COMPILER=$toolRoot/gcc.exe" `
    "-DCMAKE_CXX_COMPILER=$toolRoot/g++.exe" `
    -DCMAKE_BUILD_TYPE=Release -DENABLE_QT=OFF -DENABLE_NOGUI=OFF `
    -DENABLE_CUBEB=OFF -DENABLE_TESTS=OFF -DENABLE_SDL=OFF `
    -DUSE_MGBA=OFF -DUSE_RETRO_ACHIEVEMENTS=OFF -DUSE_DISCORD_PRESENCE=OFF `
    -DUSE_UPNP=OFF -DENABLE_AUTOUPDATE=OFF `
    "-DCMAKE_PROJECT_INCLUDE=$nativeRoot/cmake/dolphin_runtime_windows.cmake"
if ($LASTEXITCODE -ne 0) { throw 'Dolphin configuration failed.' }
& cmake --build $buildRoot --target dolphin_runtime --parallel $Jobs
if ($LASTEXITCODE -ne 0) { throw 'Dolphin compilation failed.' }
$runtime = Join-Path $nativeRoot 'build/windows-x64/dolphin_runtime.dll'
$destination = Join-Path $repoRoot 'dotnet/RetroHub.App/Platforms/Windows/libs/x64/dolphin_runtime.dll'
Copy-Item -LiteralPath $runtime -Destination $destination -Force
Write-Output 'Dolphin runtime copied into the app. Rebuild RetroHub to deploy it.'
