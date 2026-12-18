using System.Globalization;

namespace Tala.Core.Input;

public enum HotkeyTransition
{
    None,
    Pressed,
    Released,
}

/// <summary>
/// State of a push-to-talk key chord, e.g. Ctrl+Alt. Each part of the chord is a group of keys,
/// holding any one of them is enough ("Ctrl" = left or right Ctrl). The chord is active when all parts are held.
/// Works with platform-neutral <see cref="Key"/> values; the platform hotkey source maps its key codes and forwards events.
/// </summary>
public sealed class HotkeyChord
{
    private static readonly Dictionary<string, Key[]> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = [Key.LeftCtrl, Key.RightCtrl],
        ["LCtrl"] = [Key.LeftCtrl],
        ["RCtrl"] = [Key.RightCtrl],
        ["Alt"] = [Key.LeftAlt, Key.RightAlt],
        ["LAlt"] = [Key.LeftAlt],
        ["RAlt"] = [Key.RightAlt],
        ["Shift"] = [Key.LeftShift, Key.RightShift],
        ["LShift"] = [Key.LeftShift],
        ["RShift"] = [Key.RightShift],
        ["Win"] = [Key.LeftMeta, Key.RightMeta],
        ["LWin"] = [Key.LeftMeta],
        ["RWin"] = [Key.RightMeta],
        ["Meta"] = [Key.LeftMeta, Key.RightMeta],
        ["LMeta"] = [Key.LeftMeta],
        ["RMeta"] = [Key.RightMeta],
        ["Space"] = [Key.Space],
        ["CapsLock"] = [Key.CapsLock],
        ["ScrollLock"] = [Key.ScrollLock],
        ["Pause"] = [Key.Pause],
        ["Insert"] = [Key.Insert],
        ["Apps"] = [Key.Menu],
        ["Menu"] = [Key.Menu],
    };

    private readonly List<Key[]> _groups;
    private readonly HashSet<Key> _relevant;
    private readonly HashSet<Key> _down = [];
    private bool _active;

    // After being cancelled by another key, the chord activates again only after release, otherwise auto-repeat would trigger it.
    private bool _blockedUntilRelease;

    private HotkeyChord(List<Key[]> groups)
    {
        _groups = groups;
        _relevant = [.. groups.SelectMany(g => g)];
    }

    /// <summary>A single key without other parts. Only then does suppressing the key make sense (Hotkey.Suppress).</summary>
    public bool IsSingleKey => _groups.Count == 1 && _groups[0].Length == 1;

    public bool IsActive => _active;

    public bool IsChordKey(Key key) => _relevant.Contains(key);

    /// <summary>
    /// Key names: Ctrl, Alt, Shift, Win or Meta (with an L/R prefix for a specific side), F1 to F24, Space, CapsLock,
    /// ScrollLock, Pause, Insert, Apps or Menu.
    /// </summary>
    public static HotkeyChord Parse(IEnumerable<string> keys)
    {
        var groups = new List<Key[]>();
        foreach (var raw in keys)
        {
            var key = raw.Trim();
            if (key.Length == 0)
                continue;
            groups.Add(ParseKey(key) ?? throw new FormatException(
                $"Unknown key \"{raw}\" in Hotkey.Keys. Use Ctrl, Alt, Shift, Win (also with L/R), F1 to F24, Space, CapsLock, ScrollLock, Pause, Insert or Apps."));
        }

        if (groups.Count == 0)
            throw new FormatException("Hotkey.Keys is empty.");

        return new HotkeyChord(groups);
    }

    private static Key[]? ParseKey(string key)
    {
        if (Names.TryGetValue(key, out var mapped))
            return mapped;

        if (key.Length is 2 or 3 && (key[0] is 'F' or 'f')
            && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
            return [Key.F1 + (f - 1)];

        return null;
    }

    /// <summary>
    /// Key press (including auto-repeat). <paramref name="isPhysicallyDown"/> drops keys whose release
    /// the hotkey source missed (e.g. after Ctrl+Alt+Del the secure desktop gets the release), otherwise the chord would get stuck.
    /// </summary>
    public HotkeyTransition KeyDown(Key key, Func<Key, bool>? isPhysicallyDown = null)
    {
        if (!_relevant.Contains(key))
        {
            // Another key while holding = the user is pressing a shortcut like Ctrl+Alt+T, not dictating. The short recording is discarded.
            if (!_active)
                return HotkeyTransition.None;
            _active = false;
            _blockedUntilRelease = true;
            return HotkeyTransition.Released;
        }

        if (isPhysicallyDown is not null)
            _down.RemoveWhere(k => k != key && !isPhysicallyDown(k));

        // The chord has been released in the meantime (even if the source missed it), so the block no longer applies.
        if (_blockedUntilRelease && !AllHeld())
            _blockedUntilRelease = false;

        _down.Add(key);
        if (_active || _blockedUntilRelease || !AllHeld())
            return HotkeyTransition.None;

        _active = true;
        return HotkeyTransition.Pressed;
    }

    public HotkeyTransition KeyUp(Key key)
    {
        _down.Remove(key);
        if (!AllHeld())
            _blockedUntilRelease = false;

        if (!_active || AllHeld())
            return HotkeyTransition.None;

        _active = false;
        return HotkeyTransition.Released;
    }

    private bool AllHeld() => _groups.All(g => g.Any(_down.Contains));
}
