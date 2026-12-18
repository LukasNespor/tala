using Tala.Core.Input;

namespace Tala.App.Interop;

/// <summary>
/// Maps Windows virtual-key codes to platform-neutral <see cref="Key"/> values and back.
/// https://learn.microsoft.com/windows/win32/inputdev/virtual-key-codes
/// </summary>
internal static class WindowsKeyMap
{
    private static readonly Dictionary<int, Key> ToKeyMap = Build();
    private static readonly Dictionary<Key, int> ToVkMap = ToKeyMap
        .Where(p => !IsGenericModifier(p.Key))
        .ToDictionary(p => p.Value, p => p.Key);

    /// <summary>Unlisted keys map to <see cref="Key.Other"/>.</summary>
    public static Key ToKey(int vk) => ToKeyMap.GetValueOrDefault(vk, Key.Other);

    /// <summary>Virtual-key code of a key, for GetAsyncKeyState. 0 for <see cref="Key.Other"/>.</summary>
    public static int ToVirtualKey(Key key) => ToVkMap.GetValueOrDefault(key);

    // The low-level hook reports side-specific codes. The generic VK_SHIFT/VK_CONTROL/VK_MENU are mapped to the left side
    // in case some input source sends them, so they still count as the chord key and not as "another key".
    private static bool IsGenericModifier(int vk) => vk is 0x10 or 0x11 or 0x12;

    private static Dictionary<int, Key> Build()
    {
        var map = new Dictionary<int, Key>
        {
            [0xA2] = Key.LeftCtrl,
            [0xA3] = Key.RightCtrl,
            [0x11] = Key.LeftCtrl,
            [0xA4] = Key.LeftAlt,
            [0xA5] = Key.RightAlt,
            [0x12] = Key.LeftAlt,
            [0xA0] = Key.LeftShift,
            [0xA1] = Key.RightShift,
            [0x10] = Key.LeftShift,
            [0x5B] = Key.LeftMeta,
            [0x5C] = Key.RightMeta,
            [0x20] = Key.Space,
            [0x14] = Key.CapsLock,
            [0x91] = Key.ScrollLock,
            [0x13] = Key.Pause,
            [0x2D] = Key.Insert,
            [0x5D] = Key.Menu,
        };
        for (var f = 0; f < 24; f++)
            map[0x70 + f] = Key.F1 + f;
        return map;
    }
}
