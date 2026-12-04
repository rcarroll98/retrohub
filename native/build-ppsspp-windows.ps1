param([int]$Jobs = 8)
$ErrorActionPreference = 'Stop'
& python (Join-Path $PSScriptRoot 'tools/prepare_settings.py')
if ($LASTEXITCODE -ne 0) { throw 'Native settings preparation failed.' }
$nativeRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $nativeRoot
$toolRoot = 'C:/msys64/ucrt64/bin'
$previousPath = $env:PATH
try {
    $env:PATH = "$toolRoot;C:/msys64/usr/bin;$previousPath"
    $source = Join-Path $repoRoot 'retro/third_party/ppsspp'
    $bufferLock = Join-Path $source 'Windows/BufferLock.h'
    $bufferText = [IO.File]::ReadAllText($bufferLock)
    [IO.File]::WriteAllText($bufferLock, $bufferText.Replace('m_p2DBuffer(NULL)', 'm_p2DBuffer(nullptr)'))
    $build = Join-Path $nativeRoot 'build/ppsspp-windows'
    & cmake -S $source -B $build -G Ninja `
        "-DCMAKE_MAKE_PROGRAM=$toolRoot/ninja.exe" `
        "-DCMAKE_C_COMPILER=$toolRoot/gcc.exe" "-DCMAKE_CXX_COMPILER=$toolRoot/g++.exe" `
        -DCMAKE_BUILD_TYPE=Release -DHEADLESS=OFF -DHEADLESS_CROSS=ON -DUNITTEST=OFF `
        -DATLAS_TOOL=OFF -DUSE_DISCORD=OFF -DUSE_MINIUPNPC=OFF -DUSE_CCACHE=OFF -DOPENXR=OFF `
        "-DCMAKE_PROJECT_INCLUDE=$nativeRoot/cmake/ppsspp_runtime_windows.cmake"
    if ($LASTEXITCODE -ne 0) { throw 'PSP configuration failed.' }
    & cmake --build $build --target retrohub_emu --parallel $Jobs
    if ($LASTEXITCODE -ne 0) { throw 'PSP compilation failed.' }
    $runtime = Join-Path $nativeRoot 'build/ppsspp-windows-runtime/ppsspp_runtime.dll'
    $exports = & "$toolRoot/objdump.exe" -p $runtime
    foreach ($symbol in @('rh_emu_create', 'rh_emu_start', 'rh_ppsspp_pad_set', 'rh_ppsspp_state')) {
        if (-not ($exports -match "\b$symbol\b")) { throw "Missing PSP export: $symbol" }
    }
    $destination = Join-Path $repoRoot 'dotnet/RetroHub.App/Platforms/Windows/libs/x64'
    Copy-Item -LiteralPath $runtime -Destination (Join-Path $destination 'ppsspp_runtime.dll') -Force
    $assets = Join-Path $destination 'psp-assets'
    New-Item -ItemType Directory -Path $assets -Force | Out-Null
    Copy-Item -Path "$source/assets/*" -Destination $assets -Recurse -Force
    Write-Output 'PSP runtime staged. Rebuild RetroHub to deploy it.'
}
finally { $env:PATH = $previousPath }
