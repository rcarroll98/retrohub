"""Boot and stop PS2 twice in one process, using isolated memory cards.

Requires a local game image and BIOS directory; neither is modified.
"""
import argparse
import ctypes as C
from ctypes import wintypes as W
import pathlib
import threading
import time

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('runtime')
p.add_argument('game')
p.add_argument('bios')
p.add_argument('work')
p.add_argument('--load-state')
p.add_argument('--check-pad', action='store_true')
a = p.parse_args()
work = pathlib.Path(a.work).resolve()
work.mkdir(parents=True, exist_ok=True)
user = C.WinDLL('user32', use_last_error=True)
user.CreateWindowExW.restype = W.HWND
user.CreateWindowExW.argtypes = [W.DWORD, W.LPCWSTR, W.LPCWSTR, W.DWORD,
    C.c_int, C.c_int, C.c_int, C.c_int, W.HWND, W.HMENU, W.HINSTANCE, W.LPVOID]
user.DestroyWindow.argtypes = [W.HWND]
window = user.CreateWindowExW(0, 'STATIC', 'RetroHub PS2 restart test', 0x00CF0000,
    0, 0, 960, 720, None, None, None, None)
if not window:
    raise C.WinError(C.get_last_error())
core = C.CDLL(str(pathlib.Path(a.runtime).resolve()))
core.rh_emu_create.argtypes = [C.c_int]
core.rh_emu_create.restype = C.c_void_p
core.rh_emu_start.argtypes = [C.c_void_p, C.c_char_p, C.c_void_p, C.c_char_p, C.c_char_p, C.c_int]
core.rh_emu_last_error.restype = C.c_char_p
core.rh_emu_destroy.argtypes = [C.c_void_p]
core.rh_ps2_state.argtypes = [C.c_char_p, C.c_int, C.c_char_p, C.c_int]

def pump(call):
    result, errors = [], []
    def run():
        try:
            result.append(call())
        except BaseException as error:
            errors.append(error)
    thread = threading.Thread(target=run)
    thread.start()
    deadline = time.monotonic() + 150
    msg = W.MSG()
    while thread.is_alive():
        while user.PeekMessageW(C.byref(msg), None, 0, 0, 1):
            user.TranslateMessage(C.byref(msg))
            user.DispatchMessageW(C.byref(msg))
        if time.monotonic() > deadline:
            raise TimeoutError('Native PS2 operation did not finish in 150 seconds')
        time.sleep(.005)
    if errors:
        raise errors[0]
    return result[0]

try:
    for cycle in range(1, 3):
        session = core.rh_emu_create(3)
        if not session:
            raise RuntimeError(core.rh_emu_last_error())
        try:
            started = pump(lambda: core.rh_emu_start(session,
                str(pathlib.Path(a.game).resolve()).encode(), window,
                str(pathlib.Path(a.bios).resolve()).encode(), str(work).encode(), 2))
            if not started:
                raise RuntimeError(core.rh_emu_last_error())
            print(f'Cycle {cycle}: PS2 booted', flush=True)
            if a.load_state:
                error = C.create_string_buffer(2048)
                if not pump(lambda: core.rh_ps2_state(
                    str(pathlib.Path(a.load_state).resolve()).encode(), 1, error, len(error))):
                    raise RuntimeError(error.value.decode(errors='replace'))
                print(f'Cycle {cycle}: existing state restored', flush=True)
            time.sleep(3)
            if a.check_pad:
                core.rh_ps2_pad_set.argtypes = [C.POINTER(C.c_float), C.c_int]
                log = work / 'armsx2-retrohub.log'
                marker = 'controller bridge delivered input to PS2 port 1'
                before = log.read_text(errors='replace').count(marker)
                sample = (C.c_float * 26)()
                sample[6] = 1  # Cross, using the same bind order as Ps2PadMap.
                core.rh_ps2_pad_set(sample, len(sample))
                pump(lambda: time.sleep(1))
                sample[6] = 0
                core.rh_ps2_pad_set(sample, len(sample))
                if log.read_text(errors='replace').count(marker) <= before:
                    raise AssertionError('Controller input did not reach the live guest pad')
                print(f'Cycle {cycle}: Cross reached the guest pad after restore', flush=True)
        finally:
            pump(lambda: core.rh_emu_destroy(session))
            print(f'Cycle {cycle}: PS2 stopped', flush=True)
finally:
    user.DestroyWindow(window)
print('PASS: two PS2 lifecycles in one process', flush=True)
