using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Tala.Core.Abstractions;
using static Tala.App.Interop.NativeMethods;

namespace Tala.App.Interop;

/// <summary>
/// Vloží text přes schránku + Ctrl+V a potom schránku obnoví.
/// Omezení: obnovuje se jen textový obsah schránky (obrázky a soubory se ztratí).
/// Do oken spuštěných jako administrátor vložení nefunguje (UIPI), pokud Tala sama neběží elevated.
/// </summary>
public sealed class ClipboardTextInjector(Dispatcher dispatcher, int restoreDelayMs) : ITextInjector
{
    private Task _pendingRestore = Task.CompletedTask;

    /// <summary>
    /// Vrátí se hned po Ctrl+V, obnova schránky doběhne na pozadí. Jinak by čekání na obnovu
    /// zdržovalo stav Hotovo a zkreslovalo total_latency_ms.
    /// </summary>
    public async Task InjectAsync(string text, CancellationToken ct)
    {
        // Předchozí obnova musí doběhnout, jinak by se jako záloha uložil minulý diktát.
        await _pendingRestore;

        // Clipboard API vyžaduje STA vlákno, tedy UI dispatcher.
        var backup = await dispatcher.InvokeAsync(() =>
        {
            string? previous = null;
            try
            {
                if (Clipboard.ContainsText())
                    previous = Clipboard.GetText();
            }
            catch (COMException)
            {
                // Schránku drží jiná aplikace, záloha se nepovede.
            }

            SetClipboardWithRetry(text);
            return previous;
        }, DispatcherPriority.Send, ct);

        SendCtrlV();

        if (backup is not null)
            _pendingRestore = RestoreAsync(backup);
    }

    private async Task RestoreAsync(string backup)
    {
        try
        {
            // Cílová aplikace čte schránku asynchronně. Při příliš krátké pauze by vložila už obnovený obsah.
            await Task.Delay(restoreDelayMs);
            await dispatcher.InvokeAsync(() => SetClipboardWithRetry(backup), DispatcherPriority.Background);
        }
        catch (COMException)
        {
            // Schránku drží jiná aplikace, obnova se nepovedla. Text už je vložený, nic dalšího se nerozbije.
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
                Thread.Sleep(20); // CLIPBRD_E_CANT_OPEN, schránku má krátce otevřenou jiný proces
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
            throw new InvalidOperationException($"SendInput vložil {sent}/{inputs.Length} událostí, Win32 chyba {Marshal.GetLastWin32Error()}.");
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
    };
}
