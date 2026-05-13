import sys

if sys.platform == "win32":
    from platform_win import (
        hotkey_physically_held,
        get_foreground_window,
        get_own_window_handle,
        paste_to_window,
        get_work_area,
        get_overlay_bg,
        configure_overlay_window,
        is_mouse_button_held,
    )
elif sys.platform == "darwin":
    from platform_mac import (
        hotkey_physically_held,
        get_foreground_window,
        get_own_window_handle,
        paste_to_window,
        get_work_area,
        get_overlay_bg,
        configure_overlay_window,
        is_mouse_button_held,
    )
else:
    raise NotImplementedError(f"Unsupported platform: {sys.platform}")
