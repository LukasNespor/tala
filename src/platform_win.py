import ctypes
import ctypes.wintypes
import time

from pynput import keyboard as _kb

_VK_CONTROL = 0x11
_VK_MENU    = 0x12  # Alt


def hotkey_physically_held() -> bool:
    get = ctypes.windll.user32.GetAsyncKeyState
    return bool(get(_VK_CONTROL) & 0x8000) and bool(get(_VK_MENU) & 0x8000)


def get_foreground_window() -> int:
    return ctypes.windll.user32.GetForegroundWindow()


def get_own_window_handle(widget) -> int:
    return widget.winfo_id()


def paste_to_window(hwnd: int) -> None:
    try:
        cur = ctypes.windll.kernel32.GetCurrentThreadId()
        tgt = ctypes.windll.user32.GetWindowThreadProcessId(hwnd, None)
        ctypes.windll.user32.AttachThreadInput(cur, tgt, True)
        ctypes.windll.user32.SetForegroundWindow(hwnd)
        ctypes.windll.user32.AttachThreadInput(cur, tgt, False)
        time.sleep(0.1)
        kb = _kb.Controller()
        with kb.pressed(_kb.Key.ctrl):
            kb.press("v")
            kb.release("v")
    except Exception:
        pass


def get_work_area() -> tuple[int, int, int, int]:
    r = ctypes.wintypes.RECT()
    ctypes.windll.user32.SystemParametersInfoW(0x0030, 0, ctypes.byref(r), 0)
    return r.left, r.top, r.right, r.bottom


def is_mouse_button_held() -> bool:
    return bool(ctypes.windll.user32.GetAsyncKeyState(0x01) & 0x8000)


def get_overlay_bg() -> str:
    return "#000001"


def configure_overlay_window(win) -> None:
    win.wm_attributes("-transparentcolor", "#000001")
