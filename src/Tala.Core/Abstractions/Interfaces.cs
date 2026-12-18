using Tala.Core.Model;

namespace Tala.Core.Abstractions;

/// <summary>PCM formát, ve kterém se nahrává a posílá audio.</summary>
public sealed record AudioFormat(int SampleRate, int BitsPerSample, int Channels)
{
    public static AudioFormat Pcm16kMono { get; } = new(16_000, 16, 1);

    public int BytesPerSecond => SampleRate * Channels * BitsPerSample / 8;
}

public sealed class AudioDataEventArgs(ReadOnlyMemory<byte> data, float peak) : EventArgs
{
    /// <summary>Buffer je platný jen během volání handleru. Kdo ho potřebuje déle, musí si ho zkopírovat.</summary>
    public ReadOnlyMemory<byte> Data { get; } = data;

    /// <summary>Špičková úroveň 0..1, pro ukazatel hlasitosti v overlay.</summary>
    public float Peak { get; } = peak;
}

public interface IAudioCapture : IDisposable
{
    AudioFormat Format { get; }
    event EventHandler<AudioDataEventArgs>? DataAvailable;
    void Start();

    /// <summary>Dokončí se až po doručení posledních bufferů, ať se neuřízne konec věty.</summary>
    Task StopAsync();
}

/// <summary>
/// Poskytovatel přepisu. Streamující implementace posílá audio průběžně,
/// dávková si ho bufferuje a odešle až v <see cref="ITranscriptionSession.CompleteAsync"/>.
/// </summary>
public interface ISpeechToText
{
    string Name { get; }
    Task<ITranscriptionSession> StartSessionAsync(AudioFormat format, CancellationToken ct);
}

public interface ITranscriptionSession : IAsyncDisposable
{
    void PushAudio(ReadOnlySpan<byte> pcm);

    /// <summary>Konec audia (puštění klávesy). Vrátí finální přepis.</summary>
    Task<Transcript> CompleteAsync(CancellationToken ct);
}

/// <summary>
/// Výsledek přepisu. <paramref name="Display"/> je text s interpunkcí a velkými písmeny, vkládá se, když se korekce
/// nepoužije. <paramref name="Lexical"/> jsou slova přesně tak, jak zazněla, bez převodu čísel na číslice
/// (Azure Speech z "za druhé" dělá "za 2" a ztratí tvar slova). Pokud ho poskytovatel nemá, je null.
/// </summary>
public sealed record Transcript(string Display, string? Lexical = null)
{
    public static Transcript Empty { get; } = new("");
}

public interface ITextCorrector
{
    string Name { get; }
    Task<Correction> CorrectAsync(string transcript, CancellationToken ct);
}

/// <summary>Výsledek korekce. Tokeny jsou null, když je poskytovatel nevrací.</summary>
public sealed record Correction(string Text, int? InputTokens = null, int? OutputTokens = null);

public interface ITextInjector
{
    /// <summary>Vloží text do aktuálně aktivního okna.</summary>
    Task InjectAsync(string text, CancellationToken ct);
}

public interface IStatsRepository
{
    Task SaveAsync(DictationSession session, CancellationToken ct = default);
    Task<StatsSummary> GetSummaryAsync(DateTimeOffset? fromUtc, int typingWpm, CancellationToken ct = default);
    Task<IReadOnlyList<DictationSession>> GetRecentAsync(int count, CancellationToken ct = default);

    /// <summary>Smaže texty diktátu (přepis, lexikální podobu, výsledek). Čísla ve statistikách zůstanou.</summary>
    Task ClearTextAsync(long id, CancellationToken ct = default);
}

/// <summary>Šifrování tajných hodnot v nastavení. Implementace (DPAPI) je ve Windows projektu.</summary>
public interface ISecretProtector
{
    string Protect(string plainText);
    string Unprotect(string protectedText);
}
