param(
    [Parameter(Mandatory)][string]$SourceDir,
    [Parameter(Mandatory)][string]$BuildDir
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDir).Path
$patches = 'xenia-retrohub.patch', 'xenia-save-sync.patch', 'xenia-save-header-owner.patch'

# Use a configured x64 Xenia CMake build directory, with its compiler and
# shader tools available in the current shell.
foreach ($patchName in $patches) {
    $patch = Join-Path $PSScriptRoot "patches/$patchName"
    & git -C $source apply --ignore-space-change --reverse --check $patch 2>$null
    if ($LASTEXITCODE -ne 0) {
        & git -C $source apply --ignore-space-change --check $patch
        if ($LASTEXITCODE -ne 0) { throw "The Xenia source does not match $patchName." }
        & git -C $source apply --ignore-space-change $patch
        if ($LASTEXITCODE -ne 0) { throw "Could not apply $patchName." }
    }
}

& cmake --build $BuildDir --config Release --target xenia-app
if ($LASTEXITCODE -ne 0) { throw 'The native Xenia build failed.' }

$output = Join-Path $BuildDir 'bin/Windows'
$exe = @(
    (Join-Path $output 'Release/xenia_canary.exe')
    (Join-Path $output 'xenia_canary.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$exe) { throw 'The Xenia build did not produce xenia_canary.exe.' }

$platform = Join-Path (Split-Path -Parent $PSScriptRoot) 'dotnet/RetroHub.App/Platforms/Windows/libs/x64/xbox360'
[void][System.IO.Directory]::CreateDirectory($platform)
Copy-Item -LiteralPath $exe -Destination $platform -Force
Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination $platform -Force
