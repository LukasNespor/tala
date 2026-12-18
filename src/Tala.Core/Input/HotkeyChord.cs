using System.Globalization;

namespace Tala.Core.Input;

public enum HotkeyTransition
{
    None,
    Pressed,
    Released,
}

/// <summary>
/// Stav push-to-talk klávesové kombinace, např. Ctrl+Alt. Každá část kombinace je skupina virtual-key kódů,
/// z nichž stačí držet jeden ("Ctrl" = levý nebo pravý Ctrl). Kombinace je aktivní, když jsou drženy všechny části.
/// Bez Windows závislostí, hook v Tala.App jen předává události kláves.
/// </summary>
public sealed class HotkeyChord
{
    private static readonly Dictionary<string, int[]> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = [0xA2, 0xA3, 0x11],
        ["LCtrl"] = [0xA2],
        ["RCtrl"] = [0xA3],
        ["Alt"] = [0xA4, 0xA5, 0x12],
        ["LAlt"] = [0xA4],
        ["RAlt"] = [0xA5],
        ["Shift"] = [0xA0, 0xA1, 0x10],
        ["LShift"] = [0xA0],
        ["RShift"] = [0xA1],
        ["Win"] = [0x5B, 0x5C],
        ["LWin"] = [0x5B],
        ["RWin"] = [0x5C],
        ["Space"] = [0x20],
        ["CapsLock"] = [0x14],
        ["ScrollLock"] = [0x91],
        ["Pause"] = [0x13],
        ["Insert"] = [0x2D],
        ["Apps"] = [0x5D],
    };

    private readonly List<int[]> _groups;
    private readonly HashSet<int> _relevant;
    private readonly HashSet<int> _down = [];
    private bool _active;

    // Po zrušení jinou klávesou se kombinace znovu aktivuje až po puštění, jinak by ji spustil auto-repeat.
    private bool _blockedUntilRelease;

    private HotkeyChord(List<int[]> groups)
    {
        _groups = groups;
        _relevant = [.. groups.SelectMany(g => g)];
    }

    /// <summary>Jedna klávesa bez dalších částí. Jen u ní má smysl klávesu potlačit (Hotkey.Suppress).</summary>
    public bool IsSingleKey => _groups.Count == 1 && _groups[0].Length == 1;

    public bool IsActive => _active;

    public bool IsChordKey(int vk) => _relevant.Contains(vk);

    /// <summary>
    /// Názvy kláves: Ctrl, Alt, Shift, Win (s předponou L/R pro konkrétní stranu), F1 až F24, Space, CapsLock,
    /// ScrollLock, Pause, Insert, Apps, nebo virtual-key kód číslem (163, 0xA3).
    /// </summary>
    public static HotkeyChord Parse(IEnumerable<string> keys)
    {
        var groups = new List<int[]>();
        foreach (var raw in keys)
        {
            var key = raw.Trim();
            if (key.Length == 0)
                continue;
            groups.Add(ParseKey(key) ?? throw new FormatException(
                $"Neznámá klávesa \"{raw}\" v Hotkey.Keys. Použij Ctrl, Alt, Shift, Win (i s L/R), F1 až F24, Space, CapsLock, ScrollLock, Pause, Insert, Apps nebo virtual-key kód."));
        }

        if (groups.Count == 0)
            throw new FormatException("Hotkey.Keys je prázdné.");

        return new HotkeyChord(groups);
    }

    private static int[]? ParseKey(string key)
    {
        if (Names.TryGetValue(key, out var vks))
            return vks;

        if (key.Length is 2 or 3 && (key[0] is 'F' or 'f')
            && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
            return [0x6F + f];

        if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(key.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) && hex is > 0 and < 0xFF)
            return [hex];

        if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var dec) && dec is > 0 and < 0xFF)
            return [dec];

        return null;
    }

    /// <summary>
    /// Stisk klávesy (i auto-repeat). <paramref name="isPhysicallyDown"/> slouží k zahození kláves, jejichž puštění
    /// hook nezachytil (např. po Ctrl+Alt+Del puštění zachytí zabezpečená plocha), jinak by kombinace "visela".
    /// </summary>
    public HotkeyTransition KeyDown(int vk, Func<int, bool>? isPhysicallyDown = null)
    {
        if (!_relevant.Contains(vk))
        {
            // Jiná klávesa během držení = uživatel mačká zkratku typu Ctrl+Alt+T, ne diktát. Krátká nahrávka se zahodí.
            if (!_active)
                return HotkeyTransition.None;
            _active = false;
            _blockedUntilRelease = true;
            return HotkeyTransition.Released;
        }

        if (isPhysicallyDown is not null)
            _down.RemoveWhere(k => k != vk && !isPhysicallyDown(k));

        // Kombinace mezitím byla puštěná (i když hook puštění nezachytil), blokace už neplatí.
        if (_blockedUntilRelease && !AllHeld())
            _blockedUntilRelease = false;

        _down.Add(vk);
        if (_active || _blockedUntilRelease || !AllHeld())
            return HotkeyTransition.None;

        _active = true;
        return HotkeyTransition.Pressed;
    }

    public HotkeyTransition KeyUp(int vk)
    {
        _down.Remove(vk);
        if (!AllHeld())
            _blockedUntilRelease = false;

        if (!_active || AllHeld())
            return HotkeyTransition.None;

        _active = false;
        return HotkeyTransition.Released;
    }

    private bool AllHeld() => _groups.All(g => g.Any(_down.Contains));
}
