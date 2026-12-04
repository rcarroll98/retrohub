# Catalog and artwork sharing

Normal paired-device sync now pulls public catalog data in both directions over
the existing authenticated LAN or internet transport. Both devices need this
update. Older peers return 404 for the optional catalog endpoint and continue
syncing saves normally.

Only the table allowlist in CatalogSharing.cs is transferable: discovery games,
Wikipedia descriptions, facts, tags and gameplay, game insights, generated
collections and their reviewed memberships/hierarchy, series guides and Wikipedia
image credits. Local archive paths are stripped. Devices, credentials, settings,
folder grants, saves and play sessions are not copied by this feature. Existing
save synchronization continues separately. Private MetadataState values and
optional cached AI overview articles are not transferred.

Tables have deterministic hashes. Inventory hashes use one streaming read-only
SQLite snapshot, outside the
UI catalog lock; they do not repeatedly scan OFFSET pages. Local post-game save
capture completes before returning to the library, and network sync then continues
in the background.

Differing tables transfer in bounded 20-row
pages; records merge by primary key. A newer CheckedAt/UpdatedAt wins when
available; ties and undated rows use a stable lexical value comparison so peers
converge. No record is deleted just because another device lacks it. A cancelled
transfer retains committed pages and a per-peer/table/hash checkpoint on the next
sync. LAN sync allows three minutes; internet sync allows ten. Concurrent source
changes can require another pass to converge. This is a merge, not a replacement
of the live database. Schema mismatches fail explicitly.

Stored series-guide source hashes continue to hide stale evidence. Starting-point
records are recomputed from the merged current catalog; spoiler-safe page text is
unchanged. The local model runs on the PC, not the handheld.

Cached covers and banners (including generated PNG/JPEG art) use content-addressed,
hash-verified resumable file downloads, bounded to 16 MiB per image. Newer file
timestamps win, with hash order resolving equal timestamps. Destination names and
folders are restricted, linked files are rejected, and image magic is checked
before atomic installation. Wikipedia attribution travels with its catalog row.
Peer transfers do not make public Wikipedia requests or change download pacing.

CatalogSharingTests exercises two-way catalog/guide/cover/banner transfer with ROM
downloads off, repeat sync, private-setting exclusion, schema rejection and older
record protection. Uncertain classifications remain unclassified.
