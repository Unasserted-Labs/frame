"""Cancel our own common file dialog without sending input to the desktop."""
import ctypes
from ctypes import wintypes
from pathlib import Path
import subprocess
import time


user = ctypes.WinDLL("user32", use_last_error=True)
user.FindWindowExW.argtypes = [wintypes.HWND, wintypes.HWND, wintypes.LPCWSTR, wintypes.LPCWSTR]
user.FindWindowExW.restype = wintypes.HWND
user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
user.GetAncestor.argtypes = [wintypes.HWND, wintypes.UINT]
user.GetAncestor.restype = wintypes.HWND
user.IsWindowVisible.argtypes = [wintypes.HWND]
user.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
GA_ROOTOWNER = 3
WM_CLOSE = 0x0010


def process_id(hwnd):
    pid = wintypes.DWORD()
    user.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    return pid.value


def find_dialog(pid):
    hwnd = None
    while hwnd := user.FindWindowExW(None, hwnd, "#32770", None):
        if process_id(hwnd) != pid or not user.IsWindowVisible(hwnd):
            continue
        owner = user.GetAncestor(hwnd, GA_ROOTOWNER)
        if owner and owner != hwnd and process_id(owner) == pid:
            return hwnd
    return None


exe = Path("samples/Minimal/bin/Release/net10.0/Minimal.exe").resolve()
with subprocess.Popen([exe, "--smoke", "--cancel-save"]) as app:
    try:
        deadline = time.monotonic() + 25
        while app.poll() is None and time.monotonic() < deadline:
            dialog = find_dialog(app.pid)
            if dialog:
                if not user.PostMessageW(dialog, WM_CLOSE, 0, 0):
                    raise ctypes.WinError(ctypes.get_last_error())
                break
            time.sleep(0.05)
        else:
            raise RuntimeError("The owned Save As dialog did not appear")
        if app.wait(timeout=10):
            raise RuntimeError("Save As did not return cancellation to the owning window")
    finally:
        if app.poll() is None:
            app.kill()
