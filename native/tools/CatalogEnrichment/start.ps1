$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$worker=Join-Path $repo 'native\build\catalog-enrichment-about\CatalogEnrichment.exe'
$control=Join-Path $repo 'native\build\catalog-enrichment-jobs'
$data='C:\Users\rcarr\AppData\Local\RetroHub\local.retrohub.app\Data'
if(!(Test-Path -LiteralPath $worker)) { throw 'Publish CatalogEnrichment before starting it.' }
New-Item -ItemType Directory -Force -Path $control | Out-Null
foreach($mode in @('collections','artwork','series-guides','about')) {
    $existing=Get-CimInstance Win32_Process -Filter "Name='CatalogEnrichment.exe'" | Where-Object { $_.CommandLine.Contains($data) -and $_.CommandLine.Contains(' '+$mode+' ') }
    if($existing) { Write-Output "$mode already running: $($existing.ProcessId)"; continue }
    $stop=Join-Path $control ($mode+'.stop')
    if(Test-Path -LiteralPath $stop) { Remove-Item -LiteralPath $stop }
    $log=Join-Path $control ($mode+'.log'); $errorLog=Join-Path $control ($mode+'.error.log')
    $arguments=$mode+' "'+$data+'" qwen3:4b "'+$control+'"'
    $process=Start-Process -FilePath $worker -ArgumentList $arguments -WorkingDirectory $repo -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $errorLog -PassThru
    Set-Content -LiteralPath (Join-Path $control ($mode+'.pid')) -Value $process.Id
    Write-Output "$mode started: PID $($process.Id). Log: $log"
}
