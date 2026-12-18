using Tala.Core.Model;

namespace Tala.Core.Abstractions;

/// <summary>PCM format in which audio is recorded and sent.</summary>
public sealed record AudioFormat(int SampleRate, int BitsPerSample, int Channels)
{
    public static AudioFormat Pcm16kMono { get; } = new(16_000, 16, 1);

    public int BytesPerSecond => SampleRate * Channels * BitsPerSample / 8;
}

public sealed class AudioDataEventArgs(ReadOnlyMemory<byte> data, float peak) : EventArgs
{
    /// <summary>The buffer is valid only during the handler call. Copy it if you need it longer.</summary>
    public ReadOnlyMemory<byte> Data { get; } = data;

    /// <summary>Peak level 0..1 for the level meter in the overlay.</summary>
    public float Peak { get; } = peak;
}

public interface IAudioCapture : IDisposable
{
    AudioFormat Format { get; }
    event EventHandler<AudioDataEventArgs>? DataAvailable;
    void Start();

    /// <summary>Completes only after the last buffers are delivered, so the end of a sentence is not cut off.</summary>
    Task StopAsync();
}

/// <summary>
/// Transcription provider. A streaming implementation sends audio continuously,
/// a batch one buffers it and sends it in <see cref="ITranscriptionSession.CompleteAsync"/>.
/// </summary>
public interface ISpeechToText
{
    string Name { get; }
    Task<ITranscriptionSession> StartSessionAsync(AudioFormat format, CancellationToken ct);
}

public interface ITranscriptionSession : IAsyncDisposable
{
    void PushAudio(ReadOnlySpan<byte> pcm);

    /// <summary>End of audio (key release). Returns the final transcript.</summary>
    Task<Transcript> CompleteAsync(CancellationToken ct);
}

/// <summary>
/// Transcription result. <paramref name="Display"/> is text with punctuation and capitals, pasted when correction
/// is not used. <paramref name="Lexical"/> are the words exactly as spoken, without converting numbers to digits
/// (Azure Speech turns "za druhé" into "za 2" and loses the inflection). null when the provider has none.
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

/// <summary>Correction result. Tokens are null when the provider does not report them.</summary>
public sealed record Correction(string Text, int? InputTokens = null, int? OutputTokens = null);

public interface ITextInjector
{
    /// <summary>Pastes text into the currently active window.</summary>
    Task InjectAsync(string text, CancellationToken ct);
}

public interface IStatsRepository
{
    Task SaveAsync(DictationSession session, CancellationToken ct = default);
    Task<StatsSummary> GetSummaryAsync(DateTimeOffset? fromUtc, int typingWpm, CancellationToken ct = default);
    Task<IReadOnlyList<DictationSession>> GetRecentAsync(int count, CancellationToken ct = default);

    /// <summary>Deletes the texts of a dictation (transcript, lexical form, result). The numbers in the statistics stay.</summary>
    Task ClearTextAsync(long id, CancellationToken ct = default);
}

/// <summary>Encryption of secret values in the settings. The implementation (DPAPI) is in the Windows project.</summary>
public interface ISecretProtector
{
    string Protect(string plainText);
    string Unprotect(string protectedText);
}
