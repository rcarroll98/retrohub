param([string]$Installer = '')
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (!$Installer) { $Installer = Join-Path $repo 'dist/RetroHub-Setup-x64.exe' }
$registration = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/{4F80B912-B1F7-49DC-B772-FB78DC20EB42}_is1'
if (Test-Path $registration) { throw 'This test requires no existing installer registration; it will not replace an installed app.' }
$startup = (Get-ItemProperty -LiteralPath HKCU:/Software/Microsoft/Windows/CurrentVersion/Run -Name RetroHub -ErrorAction SilentlyContinue).RetroHub
if ($startup) { throw 'This test will not change an existing RetroHub startup entry.' }
$buildRoot = [IO.Path]::GetFullPath((Join-Path $repo 'native/build'))
$testRoot = [IO.Path]::GetFullPath((Join-Path $buildRoot ('installer-smoke-' + [Guid]::NewGuid().ToString('N'))))
if (!$testRoot.StartsWith($buildRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid test directory.' }
$catalog = Join-Path $env:LOCALAPPDATA 'RetroHub/local.retrohub.app/Data/retrohub.db'
$catalogHash = if (Test-Path -LiteralPath $catalog) { (Get-FileHash -LiteralPath $catalog -Algorithm SHA256).Hash } else { $null }
$uninstaller = Join-Path $testRoot 'unins000.exe'
try {
    $setup = Start-Process -FilePath $Installer -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS="!startup,!desktopicon"',('/DIR="' + $testRoot + '"'),('/LOG="' + $buildRoot + '/installer-smoke.log"')) -WindowStyle Hidden -PassThru -Wait
    if ($setup.ExitCode -ne 0) { throw "Test installation failed: $($setup.ExitCode)" }
    foreach ($name in @('RetroHub.App.exe','coreclr.dll','Microsoft.UI.Xaml.dll','retrohub_tailcat.dll')) {
        $installed = Join-Path $testRoot $name
        if (!(Test-Path -LiteralPath $installed)) { throw "Missing installed file: $name" }
        $source = Join-Path $buildRoot ('windows-installer/app/' + $name)
        if ((Get-FileHash $source).Hash -ne (Get-FileHash $installed).Hash) { throw "Installed payload differs: $name" }
    }
    if ((Get-ItemProperty -LiteralPath HKCU:/Software/Microsoft/Windows/CurrentVersion/Run -Name RetroHub -ErrorAction SilentlyContinue).RetroHub) { throw 'Startup was unexpectedly enabled by the test.' }
    Write-Output 'Installer extracted the self-contained payload correctly; startup remained disabled for the test.'
} finally {
    if (Test-Path -LiteralPath $uninstaller) {
        $remove = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -PassThru -Wait
        if ($remove.ExitCode -ne 0) { throw "Test uninstall failed: $($remove.ExitCode)" }
    }
}
if (Test-Path $registration) { throw 'Test installation registration was not removed.' }
if ($catalogHash -and $catalogHash -ne (Get-FileHash -LiteralPath $catalog -Algorithm SHA256).Hash) { throw 'The user catalog changed during the install/uninstall test.' }
Write-Output 'Uninstall removed the test registration and preserved the user catalog.'
