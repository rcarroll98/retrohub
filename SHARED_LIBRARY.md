# Shared game library

Choose **Options → ROM library (system subfolders) → Choose folder**. On Android,
select **Internal storage → ROMs → Use this folder**. The Android system must
grant folder access through that picker. Separate console-folder choices remain
available for layouts without system subfolders.

Folder locations and Android access information / macOS bookmarks are saved in
the local SQLite database and restored on startup. Existing preference-based
folder settings migrate automatically. These paths and access tokens are never
sent to other devices.

Supported subfolder names include `ps2`, `gc`/`gamecube`, `wii`, `gba`, `xbox`,
and `psp`, plus their long-name aliases. Other systems' folders are ignored.
Loose files directly in the selected root use extension-based detection; use
the per-console folder choices when ambiguous `.iso` files need classification.

The first scan hashes games in the background. Desktop files stay in their
original folders; Android document-provider files are indexed through the
persisted read grant. Scanning does not duplicate the whole ROM collection.
Filename extensions are retained in the shared manifest for downloaded files.
Source files changed since indexing are not served under the old hash.

Pair devices in **Devices**, keep both RetroLink apps open, and connect them over
the same reachable network / configured Tailscale addresses. Library metadata
and saves exchange every 15 seconds; folders are rescanned every minute and
after selection or returning to the library. Android suspends serving when the
app leaves the foreground. Windows can continue serving while open.

A remote game appears in the library without downloading its ROM. Open its
details and choose **Download game**. Progress shows bytes and percentage;
**Cancel download** keeps the partial download for resume. Reconnect to a device
holding the game and press Download again to continue. Incoming bytes are
verified against SHA-256 before the game becomes installed / Play is enabled.
Downloads are stored in this app's private local library, leaving source files
untouched. Playing a local Android provider-backed file also materializes a
verified private copy when its native emulator needs a filesystem path.

Only save snapshots and states download automatically. ROM transfer requires
the Download action. Large-file verification streams bytes instead of loading
the entire ROM into memory. Concurrent requests for the same hash serialize to
protect the resumable partial file. Disconnected source devices leave catalog
entries available for later download; changed/deleted sources are shown as
unavailable after refresh.

Tests cover database reopen, private-path exclusion from manifests, console
subfolder detection, indexed source invalidation, metadata-only peer exchange,
automatic save exchange, explicit/resumed game download, provider-backed reads,
private materialization and preservation of the original filename extension.
