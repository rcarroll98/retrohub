$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$control=Join-Path $repo 'native\build\catalog-enrichment-jobs'
New-Item -ItemType Directory -Force -Path $control | Out-Null
foreach($mode in @('collections','artwork','series-guides','about')) { Set-Content -LiteralPath (Join-Path $control ($mode+'.stop')) -Value 'Pause requested' }
Write-Output 'Pause requested for all jobs. Completed work remains saved. Use start.ps1 to resume.'
