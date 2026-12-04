# Embedded xemu on Windows x64

The current Windows source checkout is `retro/third_party/xemu`. Build it with
MSYS2 UCRT64, SDL and OpenGL enabled, targeting `i386-softmmu`. Preserve Ninja's
link response file with `ninja -d keeprsp qemu-system-i386.exe`, then run:

```
python native/link_xemu_windows.py native/build/xemu-windows
```

The link helper adds the embedded exports and `xemu_longjmp_win64.S`. QEMU saves
contexts with `_setjmp(env, NULL)` because its generated frames have no SEH
unwind information. UCRT rejects this NULL frame in the RetroHub host. The
DLL-local jump implementation restores the MinGW x64 jump buffer without
unwinding; do not substitute the ordinary UCRT import or enable SEH unwinding.
It restores nonvolatile integer/SIMD registers and floating-point control state.

In `ui/xemu.c`, the embedded entry must call `xemu_main`, not executable `main`:
MinGW inserts constructor initialization into `main`, which would initialize
the already-loaded DLL twice.

Build libepoxy 1.5.10 (commit `c84bc9459357a40e46e2fec0408d04fbdde2c973`) with WGL
only. EGL auto-discovery can load an unrelated `libEGL.dll` from the host's
environment and abort during OpenGL initialization:

```
meson setup native/build/epoxy-wgl native/deps-src/libepoxy-1.5.10 -Degl=no -Dglx=no -Dx11=false -Dtests=false -Ddocs=false -Dbuildtype=release
ninja -C native/build/epoxy-wgl
```

Stage `xemu_runtime.dll` and `libepoxy-0.dll` in
`dotnet/RetroHub.App/Platforms/Windows/libs/x64` and `native/build/windows-x64`.
For an existing Debug output, update its copies too (including the historical
`xemu_runtime.built.dll` alias). Close RetroHub before replacing loaded DLLs.

Verification must include clicking Play in the actual .NET app. A standalone
native host alone does not reproduce the UCRT host-dependent failure.

The focused generated-frame regression check (MSYS2 UCRT64) is:

```
gcc -O2 -Wall -Wextra -Werror native/tests/xemu_jump_win64.c native/src/xemu_longjmp_win64.S -o native/build/xemu-jump-test.exe
native/build/xemu-jump-test.exe
```
