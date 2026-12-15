param(
    [Parameter(Mandatory)][string]$SourceDir
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDir).Path
$app = Join-Path (Split-Path -Parent $PSScriptRoot) 'dotnet/RetroHub.App/Platforms/Android/libs'
$wrapper = Join-Path $source 'gradlew.bat'
if (!(Test-Path -LiteralPath $wrapper)) {
    throw 'SourceDir must point to the Xendroid+ checkout with its Android SDK configured.'
}

Push-Location $source
try {
    & $wrapper --console=plain :emulator-core:assembleDebug
    if ($LASTEXITCODE -ne 0) { throw 'The Xendroid+ core build failed.' }
} finally {
    Pop-Location
}

$archive = [System.IO.Compression.ZipFile]::OpenRead(
    (Join-Path $source 'emulator-core/build/outputs/aar/emulator-core-debug.aar'))
try {
    $files = @{
        'classes.jar' = 'xendroid-core.jar'
        'jni/arm64-v8a/libe.so' = 'arm64-v8a/libe.so'
        'jni/arm64-v8a/libhardware_ProcessorInfo.so' = 'arm64-v8a/libhardware_ProcessorInfo.so'
    }
    foreach ($library in $archive.Entries) {
        if ($library.FullName -match '^jni/arm64-v8a/[^/]+\.so$') {
            $files[$library.FullName] = 'arm64-v8a/' + $library.Name
        }
    }
    foreach ($entry in $files.Keys) {
        if ($null -eq $archive.GetEntry($entry)) { throw "Xendroid+ AAR is missing $entry." }
    }
    foreach ($entry in $files.Keys) {
        $destination = Join-Path $app $files[$entry]
        [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($entry), $destination, $true)
    }
    Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $app 'xendroid-LICENSE.txt') -Force
    Copy-Item -LiteralPath (Join-Path $source 'emulator-core/src/main/cpp/xenia/LICENSE') -Destination (Join-Path $app 'xenia-LICENSE.txt') -Force
    Copy-Item -LiteralPath (Join-Path $source 'app/src/main/assets/settings-profiles/recommended.json') -Destination (Join-Path $app 'xendroid-recommended.json') -Force
    Copy-Item -LiteralPath (Join-Path $source 'emulator-core/consumer-rules.pro') -Destination (Join-Path $app 'xendroid-keep.pro') -Force
} finally {
    $archive.Dispose()
}
