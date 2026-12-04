# Android implementation status

The Xbox activity now has its own Pause/Resume overlay. Controller Guide/PS,
Android Back (including the modern Back callback), Escape and the on-screen Pause
button toggle that overlay instead of exiting. D-pad/stick and A/Cross navigate
the overlay; B/Start resumes. Only Exit to library closes the player and returns
normal saves to the MAUI sync flow. Lifecycle/surface interruptions pause without
discarding the session; a replacement native window is retained safely and passed
to the presentation thread. The separate internal Xbox process remains necessary
for upstream worker cleanup. Xbox portable save states are still unsupported.
On the connected phone, the on-screen Pause, Android Back and controller Guide
opened/toggled the overlay without ending the Xbox activity. D-pad selection and
A/Cross resumed it. Two Home/return cycles retained the same Xbox process; recent
logs had no repeated abandoned-surface presentation errors. Exit-to-library normal
save capture remains the existing flow, rather than automatic save-state capture.

GameCube display recovery now forwards a destroyed surface to Dolphin as a null
window, pauses rendering before detaching, and resumes on the replacement surface
only if the game was running before the interruption. Manual pause is retained.
The game SurfaceView requests KeepScreenOn while visible. Aspect ratio is unchanged.
Repeated save-state imports skip existing verified blobs and app-level peer sync
runs off the UI thread to avoid large-payload work blocking controls. These changes
are covered by import/transport tests. On the connected Samsung, a clean New Game
advanced from the title into the animated forest, mansion approach, and door
scenes. A Home/return cycle kept the same process and rendering continued.
The visible game view holds Android's keep-screen-on window flag.

Luigi's Mansion's bundled `GameSettings/GLM.ini` disables dual core as recommended
by its Dolphin compatibility notes. The device runs a `CPU-GPU thread`, confirming
that profile was applied. Options now has **Start without state**: it stops the
current session and restarts without automatic state restoration, retaining normal
in-game saves and state history. This also gives recovery from a state captured
after a game had already stalled. Automatic state saving on exit stays disabled.
Twenty-six relevant state, compatibility, and pad-mapping tests pass. Extended
gameplay and physical controller confirmation remain separate device checks.

The MAUI Android UI, peer transport, SQLite state storage, game details page,
and Menu + Select shortcut are present. Automatic save-state capture on exit
is intentionally not enabled. Manual saving and compatible-state resume remain.

Android now registers its extracted native-library directory with the shared
emulator loader. State APIs use Android `.so` names, and the project packages
all arm64-v8a native dependencies instead of only the bridge library.

The embedded build uses the Android ARM64 ARMSX2/PCSX2 core for PS2,
`libdolphin_runtime.so` for GameCube/Wii and `libhakux_runtime.so` for Xbox.
The main bridge links PS2 and imports the other cores' C APIs.
PS2 uses Oboe audio and OpenGL ES; Dolphin uses native OpenSL ES without
depending on the standalone Dolphin app's Java AudioUtils class. The stock
Dolphin Java controller frontend is excluded from this MAUI embedding.
Resources are bundled as APK assets and copied to private app storage before
the first game starts. The app requires Android 9/API 28 and ARM64; PS2 and
Dolphin are built for API 26 and hakuX for API 28. Xbox uses Vulkan and AAudio.

The BIOS picker imports the selected document-provider tree into private app
storage and persists that filesystem path only after a successful copy. It
preserves subfolders and originals, rejects unsafe/duplicate names, and bounds
imports to 512 MB, 4096 entries and 16 directory levels. Failed imports remove
only their own partial directory. Re-select an old URI-only BIOS preference
once to import it. Game-folder scanning of `content://` trees is implemented:
persisted picker grants allow indexing and serving provider-backed game files.
The general ROM library option detects supported system subfolders; per-system
folder choices remain available. Paths/access information persist in SQLite,
with automatic migration of older preferences. Add still imports individual
game files using provider streams.

Paired devices exchange library metadata automatically while open. Remote games
have a Download game action with progress/cancellation/resume; ROMs do not copy
automatically during save sync. Downloads are verified and stored privately.
See `SHARED_LIBRARY.md` for setup, folder detection and transfer behavior.

Installed build tools:

- MAUI Android workload 10.0.110 with Android SDK pack 36.1.118.
- Microsoft OpenJDK 21 at `C:/Program Files/Microsoft/jdk-21.0.13.21-hotspot`.
- Android API 36, build tools 36.0.0 and platform tools under `native/build/android-sdk`.
- Official NDK r29 (29.0.14206865) under
  `native/build/android-tools/ndk-extracted/android-ndk-r29`.

Native build logs are in `native/build/android-tools` and `native/build`.
The standalone APK was updated on a connected Samsung SM-F776U and cold-launch
tested successfully: its main activity remained foreground with a stable
process and no startup exception after fixing assembly embedding. Gameplay,
audio, controller input and native state operations still need phone testing.

The generated debug-signed APK is
`dotnet/RetroHub.App/bin/Debug/net10.0-android/android-arm64/local.retrohub.app-Signed.apk`.
`native/verify-android.py` checks ELF64/AArch64 architecture, native startup,
controller and state exports, and the bundled resource trees. The unstripped
libraries remain under `native/build/android-arm64`; the APK receives stripped
copies to avoid shipping hundreds of megabytes of debug information.

Sideloaded Debug APKs explicitly set `EmbedAssembliesIntoApk=true`. The SDK's
Fast Deployment default omits .NET assemblies and aborts at startup on a phone
without IDE-deployed files. The APK verifier now rejects a missing managed
payload in addition to checking native cores. Reinstall the corrected APK over
the old version; clearing cache or app data does not repair that packaging error.

Android controller passthrough is implemented for one active gamepad on PS2
and Dolphin's GameCube port 1. It handles face/shoulder/stick buttons, D-pad,
both sticks, analog triggers, Start + Select menu shortcut, available Mode/Guide
events and menu navigation. Samples are neutralized while options are open,
on disconnect and when the activity pauses. PS2 pressures are applied by its
CPU thread through `rh_ps2_pad_set`; Dolphin uses `rh_dolphin_pad_set` from its
loaded runtime. Haptics, touch controls and Wii Remote emulation are not added.
Physical gamepads and the document-provider picker still need device testing.
Imported game files use private storage;
native PS2 `content://` calls explicitly report unsupported rather than trying
to use standalone ARMSX2 Java classes.

PSP now uses the embedded ARM64 `libppsspp_runtime.so`, with Vulkan rendering,
AAudio output and the bundled PPSSPP assets/movie codecs. The main bridge
imports its C API; physical gamepad input and manual save-state operations
use that runtime. Android document-backed ROMs are materialized privately
before native boot. Saves stay in the per-game private memstick folder;
shader caches use Android's cache directory. The standalone PPSSPP Java
activity, storage and text-renderer callbacks are excluded from this host.
Touch gameplay controls are not implemented.

On-device PSP startup was verified with Gran Turismo on Android 17: the core
boots and presents the game's startup video with audio. The Android SurfaceView
handler deliberately suppresses MAUI's background mapping, which otherwise paints
over the native video surface and leaves a black screen while sound continues.
This confirms startup presentation, not a complete gameplay or controller test.

Android fullscreen now hides status/navigation bars, allows content at the
display cutout and restores system UI on exit. The PSP renderer is notified
when its surface size changes, so its output fills the available height after
fullscreen/orientation changes. Original PSP proportions are preserved; wide
phones still have side margins. Verified on the connected phone with Gran Turismo.
The preserved pre-update state restored with this runtime, and a new state
synced to the PC and passed native Windows restore/save/load/clean-shutdown checks.
Both tested Android fingerprints are approved by the Windows package for that ROM.

Xbox runs in the app's own `:xbox` activity process, with its native core linked
into the APK. This isolates hakuX's process-global JIT/GPU workers and signal
handling from the MAUI library. Exit game or Android Back stops the guest and
returns to the library; only the Xbox process terminates. Each launch starts
fresh. Physical controller input, disconnect reset and background pause are
implemented. No Xbox BIOS import or separate hakuX installation is needed.
Touch gameplay controls are not implemented.

Xbox normal saves (the game's own Save menu) now transfer between hakuX's
`Partition1/UDATA`/`TDATA` files and xemu's FATX user partition. The app syncs
before launch and captures existing save files after a normal exit. This does
not create a save state or invoke the game's save action. Start + Select opens the Xbox menu. Xbox save transfers use normal in-game
saves, since hakuX/xemu save states are incompatible.
See `STATE_SYNC.md` for supported HDD formats, backup and conflict behavior.

Build the four cores, stage their shared C++ dependency and build the APK:

```powershell
# First checkout only: fetch pinned hakuX graphics/network/FEX dependencies.
./native/fetch-hakux-deps.ps1
./native/build-android.ps1
```

Save-state compatibility requires the exact game hash and native-runtime
fingerprint, with explicit directional approvals for tested build pairs.
Gran Turismo's Android PSP state was restored with the packaged Windows PSP
runtime, followed by a Windows save/load roundtrip and clean shutdown.
The Windows package includes that game/build approval; other combinations
remain restricted. Rebuilding either native runtime invalidates the approval.
Windows-to-Android restoration has not been approved. See `STATE_SYNC.md`.

Luigi's Mansion (USA), NKit GameCube image, now reaches its title/intro screen
on the connected Android phone. Verified stop-to-library and reopening in the
same process. Embedded Dolphin excludes the standalone Java USB GC-adapter
backend; ordinary app gamepad input is retained. Resource paths are published
through libc `setenv`, Dolphin's Sys directory is configured once per process,
and the required Android analytics-value callback is registered with reporting
disabled. These fix three independently reproduced native startup failures.
Full gameplay and physical USB GameCube-adapter support are not validated.

Dolphin fullscreen/orientation changes now forward the current native surface
through `rh_dolphin_resize`. The graphics thread recreates its EGL window
surface, matching Dolphin's Android frontend, rather than using the desktop
resize notification whose Android `Update()` implementation is empty.
Verified Luigi's Mansion fills the display height without the stale top gap.
Original game proportions are retained, including the necessary side margins.
