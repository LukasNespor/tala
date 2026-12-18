using System.Runtime.InteropServices;
using Tala.Core.Input;
using static Tala.App.Interop.NativeMethods;

namespace Tala.App.Interop;

/// <summary>
/// Globální push-to-talk hook (WH_KEYBOARD_LL) nad klávesovou kombinací, např. Ctrl+Alt.
/// Logiku kombinace řeší <see cref="HotkeyChord"/>, hook jen filtruje a předává události kláves.
/// Musí být vytvořen na vlákně s message loopem (WPF UI vlákno).
/// Callback musí být rychlý: Windows hook potichu odpojí, pokud překročí LowLevelHooksTimeout.
/// Proto se události jen přeposílají a práce se dělá jinde.
/// </summary>
public sealed class LowLevelKeyboardHook : IDisposable
{
    private readonly HotkeyChord _chord;
    private readonly bool _suppress;
    private readonly LowLevelKeyboardProc _proc; // držet referenci, jinak ji GC uklidí a hook spadne
    private IntPtr _hook;

    /// <param name="suppress">Potlačit klávesu pro ostatní aplikace. Jen u jedné klávesy, modifikátory by přestaly fungovat všude.</param>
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

        // Vlastní SendInput (Ctrl+V) a jiné syntetické vstupy přeskočit.
        if ((data.flags & LLKHF_INJECTED) != 0)
            return CallNextHookEx(_hook, nCode, wParam, lParam);

        // AltGr posílá falešný levý Ctrl. Bez tohoto filtru by psaní @ nebo { (AltGr+V, AltGr+B) spustilo Ctrl+Alt.
        if (data.vkCode == VK_LCONTROL && data.scanCode == ALTGR_FAKE_LCONTROL_SCANCODE)
            return CallNextHookEx(_hook, nCode, wParam, lParam);

        var vk = (int)data.vkCode;
        var msg = (int)wParam;
        var transition = msg switch
        {
            WM_KEYDOWN or WM_SYSKEYDOWN => _chord.KeyDown(vk, IsPhysicallyDown),
            WM_KEYUP or WM_SYSKEYUP => _chord.KeyUp(vk),
            _ => HotkeyTransition.None,
        };

        if (transition == HotkeyTransition.Pressed)
            Pressed?.Invoke(this, EventArgs.Empty);
        else if (transition == HotkeyTransition.Released)
            Released?.Invoke(this, EventArgs.Empty);

        return _suppress && _chord.IsChordKey(vk) ? 1 : CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool IsPhysicallyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
