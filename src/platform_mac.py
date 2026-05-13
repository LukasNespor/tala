import os
import time

from pynput import keyboard as _kb


def hotkey_physically_held() -> bool:
    try:
        from Quartz import CGEventSourceKeyState, kCGEventSourceStateHIDSystemState
        kVK_Control = 0x3B
        kVK_Option  = 0x3A
        return (
            bool(CGEventSourceKeyState(kCGEventSourceStateHIDSystemState, kVK_Control))
            and bool(CGEventSourceKeyState(kCGEventSourceStateHIDSystemState, kVK_Option))
        )
    except ImportError:
        return False


def get_foreground_window() -> int | None:
    try:
        from AppKit import NSWorkspace
        app = NSWorkspace.sharedWorkspace().frontmostApplication()
        return int(app.processIdentifier()) if app else None
    except ImportError:
        return None


def get_own_window_handle(widget) -> int:
    return os.getpid()


def paste_to_window(pid: int) -> None:
    try:
        from AppKit import NSRunningApplication, NSApplicationActivateIgnoringOtherApps
        target = NSRunningApplication.runningApplicationWithProcessIdentifier_(pid)
        if target:
            target.activateWithOptions_(NSApplicationActivateIgnoringOtherApps)
        time.sleep(0.1)
        kb = _kb.Controller()
        with kb.pressed(_kb.Key.cmd):
            kb.press("v")
            kb.release("v")
    except Exception:
        pass


def get_work_area() -> tuple[int, int, int, int]:
    try:
        from AppKit import NSScreen
        screen = NSScreen.mainScreen()
        sh = screen.frame().size.height
        vf = screen.visibleFrame()
        left   = int(vf.origin.x)
        top    = int(sh - vf.origin.y - vf.size.height)
        right  = int(vf.origin.x + vf.size.width)
        bottom = int(sh - vf.origin.y)
        return left, top, right, bottom
    except ImportError:
        import tkinter as tk
        root = tk.Tk()
        root.withdraw()
        w, h = root.winfo_screenwidth(), root.winfo_screenheight()
        root.destroy()
        return 0, 24, w, h - 60  # approximate menu bar + dock


def is_mouse_button_held() -> bool:
    try:
        from Quartz import CGEventSourceButtonState, kCGEventSourceStateHIDSystemState, kCGMouseButtonLeft
        return bool(CGEventSourceButtonState(kCGEventSourceStateHIDSystemState, kCGMouseButtonLeft))
    except ImportError:
        return False


def get_overlay_bg() -> str:
    return "systemTransparent"


def configure_overlay_window(win) -> None:
    win.wm_attributes("-transparent", True)
