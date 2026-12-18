using System.Runtime.InteropServices;
using Tala.Core.Abstractions;
using Tala.Core.Input;
using static Tala.App.Interop.NativeMethods;

namespace Tala.App.Interop;

/// <summary>
/// Global push-to-talk hook (WH_KEYBOARD_LL) for a key chord, e.g. Ctrl+Alt.
/// The chord logic is in <see cref="HotkeyChord"/>; the hook only filters key events, maps virtual-key codes
/// to <see cref="Key"/> (<see cref="WindowsKeyMap"/>) and forwards them.
/// Must be created on a thread with a message loop (the WPF UI thread).
/// The callback must be fast: Windows silently removes the hook if it exceeds LowLevelHooksTimeout.
/// So events are only forwarded and the work happens elsewhere.
/// </summary>
public sealed class LowLevelKeyboardHook : IHotkeySource
{
    private readonly HotkeyChord _chord;
    private readonly bool _suppress;
    private readonly LowLevelKeyboardProc _proc; // keep a reference, otherwise the GC collects it and the hook crashes
    private IntPtr _hook;

    /// <param name="suppress">Suppress the key for other applications. Single key only, otherwise modifiers would stop working everywhere.</param>
    public LowLevelKeyboardHook(HotkeyChord chord, bool suppress)
    {
        _chord = chord;
        _suppress = suppress && chord.IsSingleKey;
        _proc = HookCallback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException($"SetWindowsHookEx selhal, Win32 chyba {Marshal.GetLastWin32Error()}.");
    }

    public event EventHandler? Pressed;
    public event EventHandler? Released;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return CallNextHookEx(_hook, nCode, wParam, lParam);

        var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

        // Skip our own SendInput (Ctrl+V) and other synthetic input.
        if ((data.flags & LLKHF_INJECTED) != 0)
            return CallNextHookEx(_hook, nCode, wParam, lParam);

        // AltGr sends a fake left Ctrl. Without this filter, typing @ or { (AltGr+V, AltGr+B on a Czech layout) would trigger Ctrl+Alt.
        if (data.vkCode == VK_LCONTROL && data.scanCode == ALTGR_FAKE_LCONTROL_SCANCODE)
            return CallNextHookEx(_hook, nCode, wParam, lParam);

        var key = WindowsKeyMap.ToKey((int)data.vkCode);
        var msg = (int)wParam;
        var transition = msg switch
        {
            WM_KEYDOWN or WM_SYSKEYDOWN => _chord.KeyDown(key, IsPhysicallyDown),
            WM_KEYUP or WM_SYSKEYUP => _chord.KeyUp(key),
            _ => HotkeyTransition.None,
        };

        if (transition == HotkeyTransition.Pressed)
            Pressed?.Invoke(this, EventArgs.Empty);
        else if (transition == HotkeyTransition.Released)
            Released?.Invoke(this, EventArgs.Empty);

        return _suppress && _chord.IsChordKey(key) ? 1 : CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool IsPhysicallyDown(Key key) =>
        WindowsKeyMap.ToVirtualKey(key) is var vk and not 0 && (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
