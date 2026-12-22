# BIOS synchronization

Updated RetroLink builds automatically exchange BIOS bundles during the existing
authenticated device sync, over local Wi-Fi or Tailcat. Both devices need the
update. Select a PlayStation 2 BIOS or Xbox BIOS folder in Options on one device;
the normal sync loop publishes it and transfers it when paired devices reconnect.
The Sync saves action also runs this sync.

Devices without a selected BIOS folder use a copy in app-private `synced-bios`
storage. Existing selected folders and files are never overwritten. Separate
content-addressed bundles preserve different BIOS collections; the first received
bundle remains the default. You can choose another BIOS folder in Options.
Paths and macOS access bookmarks stay local. Android needs no external-storage
grant for the downloaded copy. macOS receives the same shared implementation;
its build and device execution still need verification on a Mac.

PS2 includes `.bin`, `.rom`, `.rom0`, `.rom1`, `.rom2` and `.erom` firmware files
up to 8 MB each. Xbox includes `.bin`/`.rom` flash images (256 KB–4 MB, multiples
of 64 KB) and 512-byte MCPX boot ROMs. Only select firmware folders. Bundles are
limited to 128 files and 64 MB, with bounded depth, path validation, SHA-256
verification, and atomic installation. These checks identify firmware candidates,
not whether a BIOS is valid for a particular emulator.

Xbox HDD images, EEPROMs, PS2 NVRAM, configurations, and game saves are excluded.
Normal saves continue using their existing independent synchronization. The
Android hakuX core does not require an external Xbox BIOS; Windows/macOS xemu
still needs its own HDD setup. No save state is created on exit.

Tests use synthetic firmware to verify bidirectional transfers with automatic ROM
downloads disabled, idempotent bundles, rejected archive paths/machine-state
files, unchanged game libraries, older manifests, and denial to unpaired peers.
