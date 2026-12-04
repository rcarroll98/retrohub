# Native graphics controls

During play, open Options → Graphics · Internal resolution. This pauses the
game and replaces the normal action list with a controller-navigable 1×–4× menu
and Back to pause menu. 1× is native; higher values increase GPU and memory use.
The selected multiplier is stored per game in local MetadataState and requested
on the next launch. It is not copied to other devices by catalog sync, since
their hardware capabilities differ. Resume remains an explicit user action.

This is a C++ emulator control, not a scale transform on the MAUI view:

- Dolphin: optional rh_dolphin_resolution export updates GFX_EFB_SCALE.
- PS2: rh_ps2_resolution updates upscale_multiplier and applies settings through
  the emulator CPU-thread dispatcher.
- PSP: rh_ppsspp_resolution queues iInternalResolution on the render loop and
  calls NotifyRenderResized. The UI reports a request, not a completed frame.

The ABI accepts -1 to query and 1–4 to change, with zero for failure. Managed code
probes the optional export so older builds show an update-required message
instead of crashing. Windows uses the separate PS2/PSP runtimes; Dolphin uses its
own runtime on all platforms. Xbox does not expose this control and has no menu
entry. Rendering backend changes, shaders and advanced hacks are not included.

The code is shared with Mac, but the native Mac libraries require rebuilding on
a Mac before the option will work there.

Live Windows check: Settings beside Discover opens/closes Options. In Luigi's
Mansion the graphics submenu reads 1×, accepts 2×, reports 2× Current when reopened,
then accepts restoration to 1× and resumes drawing the title screen. Replacing
menu buttons invalidates queued scroll targets; detached targets are now skipped
to prevent an unhandled WinUI exception. This check used mouse input, not a
physical controller, and does not establish PS2/PSP/Android gameplay coverage.
