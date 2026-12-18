using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Tala.Core.Abstractions;
using static Tala.App.Interop.NativeMethods;

namespace Tala.App.Interop;

/// <summary>
/// Pastes text through the clipboard + Ctrl+V. By default the text stays in the clipboard, so it can be pasted again
/// when the focus was not in a text field. Optionally the original clipboard is restored afterwards;
/// only its text content is restored then (images and files are lost).
/// Pasting into windows running as administrator does not work (UIPI) unless Tala itself runs elevated.
/// </summary>
public sealed class ClipboardTextInjector(Dispatcher dispatcher, bool keepText, int restoreDelayMs) : ITextInjector
{
    private Task _pendingRestore = Task.CompletedTask;

    /// <summary>
    /// Returns right after Ctrl+V; restoring the clipboard finishes in the background. Otherwise waiting for the restore
    /// would delay the Done state and skew total_latency_ms.
    /// </summary>
    public async Task<InjectionResult> InjectAsync(string text, CancellationToken ct)
    {
        // The previous restore must finish, otherwise the last dictation would be saved as the backup.
        await _pendingRestore;

        // The clipboard API requires an STA thread, i.e. the UI dispatcher.
        var backup = await dispatcher.InvokeAsync(() =>
        {
            var previous = keepText ? null : ReadClipboardText();
            SetClipboardWithRetry(text);
            return previous;
        }, DispatcherPriority.Send, ct);

        SendCtrlV();

        if (backup is not null)
            _pendingRestore = RestoreAsync(backup);

        return InjectionResult.Pasted;
    }

    private async Task RestoreAsync(string backup)
    {
        try
        {
            // The target application reads the clipboard asynchronously. With too short a pause it would paste the restored content.
            await Task.Delay(restoreDelayMs);
            await dispatcher.InvokeAsync(() => SetClipboardWithRetry(backup), DispatcherPriority.Background);
        }
        catch (COMException)
        {
            // Another application holds the clipboard; the restore failed. The text is already pasted, nothing else breaks.
        }
    }

    private static string? ReadClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (COMException)
        {
            // Another application holds the clipboard; the backup fails.
            return null;
        }
    }

    private static void SetClipboardWithRetry(string value)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(value, false);
                return;
            }
            catch (COMException) when (attempt < 5)
            {
                Thread.Sleep(20); // CLIPBRD_E_CANT_OPEN, another process briefly has the clipboard open
            }
        }
    }

    private static void SendCtrlV()
    {
        var inputs = new[]
        {
            Key(VK_CONTROL, false),
            Key(VK_V, false),
            Key(VK_V, true),
            Key(VK_CONTROL, true),
        };

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
            throw new InvalidOperationException($"SendInput inserted {sent}/{inputs.Length} events, Win32 error {Marshal.GetLastWin32Error()}.");
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
    };
}
