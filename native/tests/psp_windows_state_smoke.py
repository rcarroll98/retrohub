"""Run a PSP state roundtrip in an isolated save folder and hidden Win32 window."""
import ctypes as C
from ctypes import wintypes as W
import argparse
import pathlib
import threading
import time

p = argparse.ArgumentParser()
p.add_argument('runtime')
p.add_argument('game')
p.add_argument('work')
p.add_argument('--load-state')
p.add_argument('--paused',action='store_true',help='Exercise state operations while the pause menu is open')
a = p.parse_args()
work = pathlib.Path(a.work).resolve()
work.mkdir(parents=True, exist_ok=True)
user = C.WinDLL('user32', use_last_error=True)
user.CreateWindowExW.restype = W.HWND
user.CreateWindowExW.argtypes = [W.DWORD, W.LPCWSTR, W.LPCWSTR, W.DWORD,
    C.c_int, C.c_int, C.c_int, C.c_int, W.HWND, W.HMENU, W.HINSTANCE, W.LPVOID]
window = user.CreateWindowExW(0, 'STATIC', 'RetroHub PSP state test', 0x00CF0000,
    0, 0, 960, 544, None, None, None, None)
if not window:
    raise C.WinError(C.get_last_error())
core = C.CDLL(str(pathlib.Path(a.runtime).resolve()))
core.rh_emu_create.argtypes = [C.c_int]
core.rh_emu_create.restype = C.c_void_p
core.rh_emu_start.argtypes = [C.c_void_p, C.c_char_p, C.c_void_p, C.c_char_p, C.c_char_p, C.c_int]
core.rh_emu_last_error.restype = C.c_char_p
core.rh_emu_destroy.argtypes = [C.c_void_p]
core.rh_emu_pause.argtypes = [C.c_void_p]
core.rh_emu_pause.restype = None
core.rh_ppsspp_state.argtypes = [C.c_char_p, C.c_int, C.c_char_p, C.c_int]
session = core.rh_emu_create(5)
def pump(call):
    result, errors = [], []
    def run():
        try: result.append(call())
        except BaseException as e: errors.append(e)
    thread = threading.Thread(target=run)
    thread.start()
    deadline = time.monotonic() + 90
    msg = W.MSG()
    while thread.is_alive():
        while user.PeekMessageW(C.byref(msg), None, 0, 0, 1):
            user.TranslateMessage(C.byref(msg))
            user.DispatchMessageW(C.byref(msg))
        if time.monotonic() > deadline:
            raise TimeoutError('Native PSP operation did not complete in 90 seconds')
        time.sleep(.005)
    if errors: raise errors[0]
    return result[0]
try:
    started = pump(lambda: core.rh_emu_start(session, str(pathlib.Path(a.game).resolve()).encode(),
        window, None, str(work / 'memstick').encode(), 2))
    if not started: raise RuntimeError(core.rh_emu_last_error())
    print('PSP booted', flush=True)
    time.sleep(3)
    if a.paused:
        pump(lambda: core.rh_emu_pause(session))
        print('PSP paused before state operations',flush=True)
    error = C.create_string_buffer(2048)
    if a.load_state:
        if not pump(lambda: core.rh_ppsspp_state(str(pathlib.Path(a.load_state).resolve()).encode(), 1, error, len(error))):
            raise RuntimeError(error.value)
        print('Phone state loaded successfully', flush=True)
    target = work / 'roundtrip.state'
    if not pump(lambda: core.rh_ppsspp_state(str(target).encode(), 0, error, len(error))):
        raise RuntimeError(error.value)
    print('Windows state saved:', target.stat().st_size, flush=True)
    if not pump(lambda: core.rh_ppsspp_state(str(target).encode(), 1, error, len(error))):
        raise RuntimeError(error.value)
    print('Windows state restored successfully', flush=True)
finally:
    print('Stopping PSP test session', flush=True)
    pump(lambda: core.rh_emu_destroy(session))
    print('PSP session stopped', flush=True)
    user.DestroyWindow(window)
    print('Test window destroyed', flush=True)
