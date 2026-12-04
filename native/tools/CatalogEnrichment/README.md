# Supported-game catalog enrichment

Two background jobs populate the installed RetroHub database and artwork cache.
They use the existing local device identity; ROMs, save snapshots and pairing
records are not changed. A read-consistent backup was saved before the first run
under native/build/local-artwork/before-bulk-enrichment.db.

Publish with:

    dotnet publish native/tools/CatalogEnrichment/CatalogEnrichment.csproj -c Release -r win-x64 --self-contained false -o native/build/catalog-enrichment-10s

Start/resume with start.ps1; pause with stop.ps1. The helpers run hidden and keep
working when RetroHub closes, while this Windows session stays running. They do
not install a service or automatically restart after reboot. The launch script
skips an already-running copy of each job. Logs, errors and PID/stop files live in
native/build/catalog-enrichment-jobs.

Collections use qwen3:4b on local Ollama. Only supported-platform descriptions are
processed. Completed batches are saved in CollectionProcessing. Invalid output
is not committed; its source batch is deferred for later retry. Repeated failures
pause for ten minutes to avoid hammering an unavailable server. Collection names
and membership remain model-generated, with exact source quotations required.

Artwork processes supported games in the paired library first, then supported
discovery entries. Existing cached images and recent missing-image results are
skipped. Image metadata is checkpointed before downloading so interrupted asset
downloads can resume without repeating both metadata requests. Transient failures
are deferred for twelve hours. Artwork requests use a separate persisted ten-second
artwork gate and honor server-requested backoff. Description metadata keeps its one-minute gate. Cached JPEG/PNG files and their attribution are saved in the same
locations the installed app already reads.

Reopen Discover to refresh its collections and covers. These jobs are separate
from the Options-page Start/Pause controls; use these scripts to pause/resume the
background runs. After a reboot, run start.ps1 again.

Picture downloads now have a persisted minimum 30-second interval shared by the app and background worker. Image-lookup requests retain their 10-second interval; server-requested backoff overrides both. The current worker output is native/build/catalog-enrichment-pictures30.
