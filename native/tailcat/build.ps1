param([ValidateSet('windows','android')][string]$Target = 'windows', [string]$Go = 'go', [string]$Ndk = '')
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$out = Join-Path $repo 'native/build/tailcat'
New-Item -ItemType Directory -Force $out | Out-Null
$savedCgo = $env:CGO_ENABLED
$env:CGO_ENABLED = '1'
$savedGoos = $env:GOOS; $savedGoarch = $env:GOARCH; $savedCc = $env:CC
Push-Location $PSScriptRoot
try {
    if ($Target -eq 'android') {
        if (!$Ndk) { $Ndk = Join-Path $repo 'native/build/android-tools/ndk-extracted/android-ndk-r29' }
        $compiler = Join-Path $Ndk 'toolchains/llvm/prebuilt/windows-x86_64/bin/aarch64-linux-android28-clang.cmd'
        if (!(Test-Path -LiteralPath $compiler)) { throw 'Set -Ndk to an installed Android NDK.' }
        $env:GOOS = 'android'; $env:GOARCH = 'arm64'; $env:CC = $compiler
        $name = 'libretrohub_tailcat.so'; $dest = Join-Path $repo 'dotnet/RetroHub.App/Platforms/Android/libs/arm64-v8a'
    } else {
        $env:GOOS = 'windows'; $env:GOARCH = 'amd64'
        $name = 'retrohub_tailcat.dll'; $dest = Join-Path $repo 'dotnet/RetroHub.App/Platforms/Windows/libs/x64'
    }
    & $Go build -p 4 -buildmode=c-shared '-ldflags=-s -w' -o (Join-Path $out $name) .
    if ($LASTEXITCODE -ne 0) { throw 'Tailcat build failed.' }
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item -LiteralPath (Join-Path $out $name) -Destination (Join-Path $dest $name) -Force
} finally { Pop-Location; $env:GOOS = $savedGoos; $env:GOARCH = $savedGoarch; $env:CC = $savedCc; $env:CGO_ENABLED = $savedCgo }
