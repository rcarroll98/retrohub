# Emulator state sync

## Xbox normal saves: hakuX Android ↔ xemu desktop

Xbox play pages omit Save state, Load state and Start without state. They skip
automatic emulator-state restoration and use the normal Xbox save import before
launch. Game details describe Continue/Load inside the game and show the in-game
snapshot timestamp instead of "no save state yet". The Start + Select shortcut
opens the game menu. The PC build for this UI is
`dotnet/RetroHub.App/bin/XboxGameSaves/RetroHub.App.exe`.

The Android APK includes the hakuX ARM64 native core. Use the game's own Save
menu, then Exit game (or Android Back) to return to the library. Existing save
files are captured and sent to paired devices using the normal snapshot
transport. Before starting Xbox, the app captures interrupted local progress,
syncs peers, checks for conflicts, and restores the downloaded normal save.
Peers must be reachable for transfer; offline saves stay local until sync.
This does **not** enable automatic save-state capture on exit.

The transfer archive contains only this XBE title ID's UDATA and TDATA files.
The game certificate identifies the title; full Xbox disc images and extracted
XISOs are recognized. EEPROM, HDD identity, BIOS, caches and other games are
excluded. Game revisions must understand the same save format; saves signed
to a particular console/profile may still need game-specific handling.

On desktop, xemu's generated `xemu.toml` identifies its actual HDD, including
an HDD outside the app's save directory. On a first restore, a single QCOW2
beside the selected BIOS folder can also be identified. Ambiguous disks stop
the launch with an explanation. Standalone QCOW2 v2/v3 with standard L1/L2
tables and 16-bit refcounts is supported (plus retail-layout raw images when
already configured). Backing files, encryption, internal snapshots, compressed
or shared clusters, extended L2 and unclean disks are rejected. The disk must
be closed. Every import edits a separate copy, verifies the exported files,
then atomically replaces the disk while retaining a `.save-backup-*` beside
it. Leave enough disk space for a complete disk copy and backup. FATX geometry,
chains, bounds and cross-links are checked before mutation.

Android restores stage each title tree and retain `.backup-*` directories.
Imports reject other title IDs, traversal, duplicate names and oversized
archives (256 MB/8192 files). A local snapshot marker preserves ancestry;
independent offline edits create a conflict instead of silently overwriting.
Open the game's details and use **Choose Xbox save** to select which progress
to use. The resolution descends from both versions and retains both histories.
Legacy archives containing only xemu settings are not restored as game saves.

The disk conversion is implemented in .NET; end users do not need Python,
qemu-img or another installed emulator. Synthetic QCOW2/FATX tests cover file
growth/deletion, preserving another title and rollback. A real paired-peer
transport test covers Android folder → desktop disk → Android folder.
Reference layouts: [hakuX](https://github.com/rfandango/hakuX) and
[xemu_tools](https://github.com/Matteo842/xemu_tools).
Phone gameplay and console-signed save compatibility still need device tests.

## Compatible emulator states

Options → **Start without state** restarts the current game without restoring an
emulator state. It keeps in-game saves and all state history. This is useful when
the most recent state captured an already stalled game; loading that snapshot
again cannot by itself repair the guest's execution state. Ordinary Play retains
its compatible-state resume behavior.

### Manual PC/Android restore across supported builds

Load state now syncs peers first, then includes states from known corresponding
Windows/Android PS2, PSP and Dolphin runtimes for the exact same ROM bytes.
PS2's PCSX2 and ARMSX2 engine identifiers are treated as one family only for
this manual path. Other-device entries are marked "check other-device format"
and require an explicit Try load. The native emulator still checks its format
and returns any failure; a failed restore pauses the game. Original state bytes
and history are retained. Unknown runtime fingerprints and Xbox states are
excluded. Xbox continues using normal in-game save sync.

This is a manual compatibility attempt for any game, not universal compatibility
or automatic approval. Automatic resume retains the exact-build or previously
tested per-game approval policy. After a successful manual restore, Save state
creates a state for the current device's build so it can resume automatically.
Use the same game revision/region on both devices. Peers must be paired and
reachable; these transfers are not a hosted cloud service. Save-on-exit remains
disabled.

Tests exercise both directions of real paired-node transfer with different
runtime fingerprints and PS2 engine aliases, strict ROM/build rejection,
retention of both states, and exclusion from automatic resume. Those transport
tests use fake native serializers. Separately, the actual Android PS2 state with
content hash `a9e1f0861ed0dc5ece0f02ec74b4917af0d089a976777ee0a2a5dd01312fa0d9`
restored twice in the Windows PS2 core on 2026-11-15. This does not prove every
game or platform direction works.

During a running game, press Start + Select (Xbox Menu + View) together to open
the menu once. Release both buttons before using the shortcut again. Choose
Save state or Load state from the menu. The shortcut itself does not save. Load state lists compatible
states. Play automatically resumes the newest compatible state available on
this device, including downloaded peer states. Compatibility requires the exact
game content and native runtime build. Without one, it starts normally using
the emulator's existing in-game saves. A failed automatic restore leaves the
game paused with a visible error and Load state / Resume controls; it does not
silently select an older save. Sync first to receive newer states from a peer.

Saving from the menu shows visible progress, success, or failure. Network sync
continues separately after a local save completes. Windows checks Menu/View
in XInput even when WinRT supplies the guest controller sample.

Click a library game to open its details page. It shows local hours played,
last played, state/save timestamps, recent states and confirmed peer sync.
Playtime starts with this update, checkpoints every five seconds, and excludes
explicit pauses. It is local to this device. A successful peer exchange checks
the remote manifest before recording a receipt for each state or in-game save;
a new local save does not inherit an older save's acknowledgement. These are
direct paired-device transfers, not a hosted cloud service.

The updated Windows executable with automatic resume is
`dotnet/RetroHub.App/bin/ResumeReady/RetroHub.App.exe`.

## Storage and transfer

Repeated peer exchanges reuse already verified immutable state rows and blobs
instead of rereading, hashing and rewriting every payload. Imports still validate
new states, reject conflicting metadata for an existing ID, and repair a missing
or truncated database blob from verified content-store bytes. App-level sync
hashing/import work runs on a worker thread so Android UI/controller timers do
not wait for that work on the main synchronization context.

SQLite stores the actual state bytes in `EmulatorStateBlobs`. `EmulatorStates`
records the game content hash, engine, native runtime fingerprint, author,
timestamp, content hash and parent state. The existing content-addressed file
store also holds a verified copy for peer transfers. State bytes are not put
inside the JSON manifest. State metadata is exchanged in the manifest's
`states` field; the existing signed, resumable file protocol transfers bytes.

States are announced only after the native operation finishes and their bytes
are stored. A failed save does not create a database entry. Import verifies
the payload's size and SHA-256 hash before registering it in the receiving
database. Independent saves retain distinct IDs instead of overwriting one
another. Regular in-game saves and memory-card snapshots remain separate.

The current maximum payload size is 256 MiB. Loading requires the exact ROM
content and native runtime fingerprint. Identical Windows runtime DLLs can
exchange states. Different emulator builds or platforms are conservatively
excluded from the load list even if the emulator might accept their format.
An explicit directional approval in `ppsspp-state-compatibility.json` can admit
a tested PSP source/target fingerprint pair for one exact ROM hash. The current
Windows package approves the staged Android runtime's Gran Turismo states after
a real native restore test. Changing either DLL/SO invalidates the pair. Reverse
Windows-to-Android restoration is not approved by this Windows-only manifest.

## Native runtime status

Windows app outputs now include Dolphin's complete `Sys` resource tree beside
the EXE, where `File::GetSysDirectory()` expects it. Previously the embedded
runtime fell back to its build-time installation prefix, which was absent on
this PC. This omitted shaders, fonts and game compatibility profiles, including
Luigi's Mansion's single-core override. `bin/DolphinPhoneStates` contains the
corrected packaging; all 2,655 resource files were compared against the source tree.
The phone's 2026-11-15 12:20 PM Luigi's Mansion state was loaded through the PC
app's normal Load state flow and rendered its Continue menu with normal colors.
That observation alone does not validate colors throughout gameplay or approve
automatic cross-platform restoration.

The Windows PS2 controller bridge now exports `rh_ps2_pad_set` from the dedicated
runtime. The app sends the Xbox pad through `Ps2PadMap`, neutralizes it while
options are open or disconnected, and the CPU thread applies it to guest port 1
after draining state-load work. Successful manual restore resumes the session
and dismisses options so controls return to the game. The native restart smoke
test's `--check-pad` verifies nonzero input reaches the actual guest pad after
restoration, using a diagnostic logged from the CPU thread. Both an Android
state and an older Windows state passed two lifecycles with the controller fix.
The current Windows executable is `dotnet/RetroHub.App/bin/Ps2Controller/RetroHub.App.exe`.

- Windows Dolphin: `rh_dolphin_state` is compiled into the rebuilt
  `dolphin_runtime.dll`. Save waits for the CPU capture and compressed-file
  write; load returns the emulator's actual restoration result.
- PSP: `rh_ppsspp_state` is implemented in the native adapter source. It queues
  work to the PSP thread and waits for PPSSPP's completion callback. The
  Windows app now uses a dedicated `ppsspp_runtime.dll` for game, pad and state
  calls. Build it with `native/build-ppsspp-windows.ps1`. The packaged DLL passed
  phone-state restore, Windows save/load and clean exit using
  `native/tests/psp_windows_state_smoke.py` in an isolated save folder.
- Windows PS2: the dedicated `pcsx2/pcsx2_runtime.dll` now builds and loads
  through the .NET session, including `rh_ps2_state` on the CPU thread.
  Native API and .NET binding smoke tests pass. Beyond Good & Evil boots to
  its language menu inside RetroLink. A live state save and load both succeeded;
  SQLite contains the 7,973,956-byte state payload. Physical controller input
  and transfer of this specific state to a second device remain unverified.
  Fastmem is disabled while its MinGW backpatch calling convention is validated.
- Xbox: portable state sync is unavailable. xemu's internal snapshots depend on
  the virtual hard drive; the app refuses to call an ordinary memory state a
  portable Xbox save. A portable disk/snapshot bundle remains to be implemented.

Older native libraries report that save states are unavailable rather than
reporting a successful save. Windows, Mac and Android controller paths contain
the shortcut; only the Windows app build has been compiled in this environment.
Physical controller input still requires validation. Real-game save/load has
been checked for the Windows PS2 runtime described above.

## Build and validation

`native/build-dolphin-windows.ps1` configures the available Dolphin checkout,
builds the embedded runtime with MinGW, and copies it into the app's native
library directory. It does not build a standalone Dolphin executable. Then
build the Windows MAUI target as usual.

The current test app is `dotnet/RetroHub.App/bin/StateTest/RetroHub.App.exe`.
It uses a separate output directory because Windows retained locks on the
previous Debug executable. Build it with:

```powershell
dotnet build dotnet/RetroHub.App/RetroHub.App.csproj -f net10.0-windows10.0.19041.0 -p:OutputPath=bin/StateTest/
```

`GameStateTests` covers database reopen, state restore, real paired-node
transfer, idempotent repeated sync, independent saves, native-save failure,
game/build rejection, damaged content, and shortcut edge behavior using an
injected emulator. These tests do not claim to validate an emulator's own
serialization. The separate live PS2 test validates the actual native save/load
path; the game continues rendering after restoration.

`native/build-pcsx2-windows.ps1` builds and packages the embedded PS2 runtime,
its resource files and dependencies. It requires the MSYS2 UCRT64 toolchain.
The package does not contain a PS2 BIOS.

Windows PS2 build changes normally reject older state fingerprints. A directional
approval in `Platforms/Windows/libs/x64/pcsx2/pcsx2-state-compatibility.json`
allows only the recorded source build, target build, and exact ROM hash.
On 2026-11-15 the existing Beyond Good & Evil state (content hash
`2c2b7d0957d908c17d97cc3eda580298e29b5c351d05a88f88ce2fdb929e9949`)
was restored twice in separate VM lifecycles within one Windows process using
`native/tests/ps2_windows_restart_smoke.py --load-state`. This validates the
listed old-build to current-build direction; it does not approve other games,
future builds, or the reverse direction. The original database records and
state bytes remain unchanged.
# JSRF Xbox save signatures

The `bin/XboxSaveSigning/RetroHub.App.exe` PC build converts the verified
41,088-byte `UDATA/5345000a/*/JSRFDATA.SAV` signature between hakuX's zero
title key and the title key derived from the selected XBE and xemu's own
configured MCPX/BIOS. Synced archives keep the hakuX representation; only
the local PC disk copy is signed for xemu. Export converts it back so PC
progress can sync to Android. Payload bytes and original archives remain
unchanged. Unknown layouts or invalid signatures fail before disk import.
Existing imported JSRF snapshots receive one migration on next launch;
disk import retains its usual HDD backup and must run with xemu stopped.
This rule is specific to JSRF, not a claim of universal Xbox compatibility.

