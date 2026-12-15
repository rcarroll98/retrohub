param(
    [Parameter(Mandatory)][string]$SourceDir,
    [Parameter(Mandatory)][string]$BuildDir
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDir).Path
$patches = 'xenia-retrohub.patch', 'xenia-save-sync.patch', 'xenia-save-header-owner.patch', 'xenia-title-occlusion.patch', 'xenia-game-profile-database.patch'

# Probe in reverse order. A newer patch can change the context used to
# recognize an older patch in a checkout that has already been built.
$patchFiles = @($patches | ForEach-Object { Join-Path $PSScriptRoot "patches/$_" })
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$probe = Join-Path $tempRoot ("retrohub-xenia-" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($probe)
try {
    $paths = Select-String -LiteralPath $patchFiles -Pattern '^\+\+\+ b/(.+)$' |
        ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique
    foreach ($path in $paths) {
        $from = Join-Path $source $path
        if (Test-Path -LiteralPath $from -PathType Leaf) {
            $to = Join-Path $probe $path
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
            Copy-Item -LiteralPath $from -Destination $to
        }
    }
    $applied = @{}
    for ($i = $patchFiles.Count - 1; $i -ge 0; $i--) {
        $patch = $patchFiles[$i]
        & git -C $probe apply --ignore-space-change --reverse $patch 2>$null
        if ($LASTEXITCODE -eq 0) { $applied[$patch] = $true }
    }
    foreach ($patch in $patchFiles) {
        if ($applied.ContainsKey($patch)) { continue }
        & git -C $source apply --ignore-space-change --check $patch
        if ($LASTEXITCODE -ne 0) { throw "The Xenia source does not match $patch." }
        & git -C $source apply --ignore-space-change $patch
        if ($LASTEXITCODE -ne 0) { throw "Could not apply $patch." }
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $probe).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $tempRoot.TrimEnd('\','/') -and
        [IO.Path]::GetFileName($resolved) -match '^retrohub-xenia-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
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
