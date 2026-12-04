param([string]$Compiler = '', [string]$VCRedist = '')
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (!$Compiler) { $Compiler = Join-Path $repo 'native/build/installer-tools/inno/ISCC.exe' }
if (!$VCRedist) { $VCRedist = Join-Path $repo 'native/build/installer-tools/vc_redist.x64.exe' }
if (!(Test-Path -LiteralPath $Compiler)) { throw 'Install Inno Setup 7 and pass -Compiler with its ISCC.exe path.' }
if (!(Test-Path -LiteralPath $VCRedist)) { throw 'Download the Microsoft x64 Visual C++ redistributable and pass -VCRedist.' }
$signature = Get-AuthenticodeSignature -LiteralPath $VCRedist
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Microsoft Corporation*') { throw 'Microsoft runtime signature validation failed.' }
$publishDir = Join-Path $repo 'native/build/windows-installer/app'
$dist = Join-Path $repo 'dist'
Push-Location $repo
try {
    & dotnet publish dotnet/RetroHub.App/RetroHub.App.csproj -f net10.0-windows10.0.19041.0 -r win-x64 -c Release --self-contained true -p:WindowsAppSDKSelfContained=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw 'Self-contained Windows publish failed.' }
    foreach ($name in @('RetroHub.App.exe','coreclr.dll','Microsoft.UI.Xaml.dll','retrohub_tailcat.dll','appicon.ico')) {
        if (!(Test-Path -LiteralPath (Join-Path $publishDir $name))) { throw "Required installer payload missing: $name" }
    }
    New-Item -ItemType Directory -Force $dist | Out-Null
    & $Compiler ("/DPublishDir=$publishDir") ("/DOutputDir=$dist") ("/DVCRedist=$VCRedist") (Join-Path $PSScriptRoot 'RetroHub.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Windows installer compilation failed.' }
    Get-FileHash -LiteralPath (Join-Path $dist 'RetroHub-Setup-x64.exe') -Algorithm SHA256
} finally { Pop-Location }
