param(
    [Parameter(Mandatory=$true)][string]$Zim,
    [string]$Database = '',
    [string]$Output = '',
    [int]$AfterProcessId = 0
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Set-Location -LiteralPath $repoRoot
if ($AfterProcessId -gt 0) {
    Write-Output "Waiting for the current bounded extraction ($AfterProcessId) before resuming."
    Wait-Process -Id $AfterProcessId -ErrorAction SilentlyContinue
}
if (!$Database) { $Database = Join-Path $repoRoot 'native/build/wikipedia-games.sqlite' }
if (!$Output) { $Output = Join-Path $repoRoot 'dist/RetroHub-Wikipedia-Games.db' }
$env:PYTHONPATH = Join-Path $repoRoot 'native/build/zim-python'
$export = [IO.Path]::ChangeExtension($Database, '.jsonl')
& python (Join-Path $PSScriptRoot 'import_zim.py') $Zim --database $Database --export $export
if ($LASTEXITCODE -ne 0) { throw 'Wikipedia extraction failed. Rerun to resume the committed checkpoint.' }
& python -c "import sqlite3,sys; c=sqlite3.connect(sys.argv[1]); r=c.execute('SELECT Value FROM State WHERE Key=?', ('complete',)).fetchone(); sys.exit(0 if r and r[0]=='yes' else 1)" $Database
if ($LASTEXITCODE -ne 0) { throw 'The scan is incomplete; rerun to resume. The incremental SQLite database is usable.' }
$pending = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Output))) ('wikipedia-' + [guid]::NewGuid().ToString('N') + '.db')
& dotnet run --project (Join-Path $PSScriptRoot 'RetroHub.WikipediaImport.csproj') --no-build -- $Database $pending
if ($LASTEXITCODE -ne 0) { throw 'Catalog conversion failed. The extracted SQLite database is still available.' }
Move-Item -LiteralPath $pending -Destination $Output -Force
Write-Output "Completed catalog: $Output"
