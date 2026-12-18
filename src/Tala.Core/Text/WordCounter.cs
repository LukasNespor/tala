namespace Tala.Core.Text;

public static class WordCounter
{
    /// <summary>Counts whitespace-separated tokens that contain at least one letter or digit.</summary>
    public static int Count(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        var count = 0;
        var inWord = false;
        var hasAlnum = false;

        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (inWord && hasAlnum) count++;
                inWord = false;
                hasAlnum = false;
                continue;
            }

            inWord = true;
            if (char.IsLetterOrDigit(c)) hasAlnum = true;
        }

        if (inWord && hasAlnum) count++;
        return count;
    }
}
