"""Check the embedded Windows PS2 API without starting a VM or using a BIOS."""
import ctypes
from pathlib import Path

path = Path(__file__).resolve().parents[1] / "build/windows-x64/pcsx2/pcsx2_runtime.dll"
runtime = ctypes.CDLL(str(path), winmode=0x1100)
for name in ("rh_emu_create", "rh_emu_start", "rh_emu_resize", "rh_emu_pause",
             "rh_emu_resume", "rh_emu_stop", "rh_emu_destroy", "rh_emu_last_error", "rh_ps2_state"):
    getattr(runtime, name)
runtime.rh_emu_create.argtypes = [ctypes.c_int]
runtime.rh_emu_create.restype = ctypes.c_void_p
runtime.rh_emu_destroy.argtypes = [ctypes.c_void_p]
runtime.rh_emu_start.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_void_p,
                                ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int]
runtime.rh_emu_start.restype = ctypes.c_int
runtime.rh_emu_last_error.restype = ctypes.c_char_p
session = runtime.rh_emu_create(3)
assert session, "The PCSX2 session could not be created"
try:
    assert runtime.rh_emu_start(session, b"unopened-test.iso", None, None, b".", 2) == 0
    assert runtime.rh_emu_last_error() == b"A native surface is required."
finally:
    runtime.rh_emu_destroy(session)
print("PS2 runtime loads with its dependencies; all APIs export; session create/destroy and validation pass.")
