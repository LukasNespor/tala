namespace Tala.Core.Input;

/// <summary>
/// Platform-neutral key identity. Each platform adapter (Windows hook, a future evdev or CGEventTap source)
/// maps its own key codes to these values, so <see cref="HotkeyChord"/> never sees platform codes.
/// Keys that are not listed arrive as <see cref="Other"/>; for the chord they only mean "another key was pressed".
/// </summary>
public enum Key
{
    Other = 0,

    LeftCtrl,
    RightCtrl,
    LeftAlt,
    RightAlt,
    LeftShift,
    RightShift,

    /// <summary>Windows key, Super on Linux, Command on macOS.</summary>
    LeftMeta,
    RightMeta,

    Space,
    CapsLock,
    ScrollLock,
    Pause,
    Insert,

    /// <summary>Context menu key (Apps on Windows).</summary>
    Menu,

    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24,
}
