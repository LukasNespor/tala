using System.Globalization;
using System.Text;

namespace Tala.Core.Pipeline;

/// <summary>
/// Rejects a correction that writes letters in a script the transcript does not use. GPT-6 Luna once turned
/// "drmolim" into "drmोलím" (Devanagari inside a Czech word, 2026-12-21); a prompt cannot rule that out.
/// </summary>
public static class CorrectionGuard
{
    /// <summary>Scripts that appear in the correction but in none of the sources, e.g. "Devanagari"; empty = the correction is fine.</summary>
    public static IReadOnlyList<string> ForeignScripts(string correction, params string?[] sources)
    {
        var allowed = new HashSet<string>();
        foreach (var source in sources)
            if (source is not null)
                allowed.UnionWith(Scripts(source));

        return Scripts(correction).Where(s => !allowed.Contains(s)).Order().ToList();
    }

    private static HashSet<string> Scripts(string text)
    {
        var scripts = new HashSet<string>();
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsLetterOrMark(rune))
                scripts.Add(ScriptOf(rune.Value));
        }
        return scripts;
    }

    private static bool IsLetterOrMark(Rune rune) =>
        Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    /// <summary>
    /// An approximation of the Unicode script by code point range: the common European scripts by name,
    /// everything else by its 128-code-point block, which separates scripts well enough for this check.
    /// </summary>
    private static string ScriptOf(int c) => c switch
    {
        <= 0x024F or (>= 0x0300 and <= 0x036F) or (>= 0x1E00 and <= 0x1EFF)
            or (>= 0x2C60 and <= 0x2C7F) or (>= 0xA720 and <= 0xA7FF) or (>= 0xFF21 and <= 0xFF5A) => "Latin",
        (>= 0x0370 and <= 0x03FF) or (>= 0x1F00 and <= 0x1FFF) => "Greek",
        (>= 0x0400 and <= 0x052F) or (>= 0x2DE0 and <= 0x2DFF) or (>= 0xA640 and <= 0xA69F) => "Cyrillic",
        >= 0x0900 and <= 0x097F => "Devanagari",
        _ => $"U+{c >> 7 << 7:X4} block",
    };
}
