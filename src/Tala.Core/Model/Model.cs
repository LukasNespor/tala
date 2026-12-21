namespace Tala.Core.Model;

public enum DictationState
{
    Idle,
    Recording,
    Transcribing,
    Correcting,
    Done,
    Error,
}

public sealed class DictationStateChangedEventArgs(DictationState state, string? detail = null) : EventArgs
{
    public DictationState State { get; } = state;
    public string? Detail { get; } = detail;
}

public enum SessionStatus
{
    Ok,
    Empty,
    Error,
}

/// <summary>One dictation. Latency is measured from key release.</summary>
public sealed record DictationSession
{
    public long Id { get; init; }
    public required DateTimeOffset StartedUtc { get; init; }
    public required int AudioMs { get; init; }
    public required string SttProvider { get; init; }
    public string? CorrectorModel { get; init; }
    public int WordsRaw { get; init; }
    public int WordsFinal { get; init; }
    public int SttLatencyMs { get; init; }
    public int? CorrectionLatencyMs { get; init; }
    public int TotalLatencyMs { get; init; }
    public required SessionStatus Status { get; init; }
    public string? Error { get; init; }

    /// <summary>Text is stored only with Stats.StoreText = true.</summary>
    public string? RawText { get; init; }

    /// <summary>Lexical form of the transcript sent to correction (only for providers that have it).</summary>
    public string? LexicalText { get; init; }
    public string? FinalText { get; init; }

    /// <summary>Correction tokens from the API response (null = no correction or an older record).</summary>
    public int? CorrectionInputTokens { get; init; }
    public int? CorrectionOutputTokens { get; init; }
}

public sealed record StatsSummary
{
    public int Sessions { get; init; }
    public int Words { get; init; }
    public TimeSpan DictationTime { get; init; }
    public double WordsPerMinute { get; init; }

    /// <summary>Estimate: typing time on a keyboard (TypingWpm) minus dictation time and waiting for the result.</summary>
    public TimeSpan EstimatedTimeSaved { get; init; }

    public int? LatencyP50Ms { get; init; }
    public int? LatencyP95Ms { get; init; }
    public int Errors { get; init; }

    /// <summary>All audio sent for transcription, including empty and failed dictations (billed as well).</summary>
    public TimeSpan TranscribedAudio { get; init; }

    /// <summary>The part of <see cref="TranscribedAudio"/> transcribed by MAI-Transcribe, which has its own price.</summary>
    public TimeSpan MaiTranscribedAudio { get; init; }

    /// <summary>Correction tokens. Estimated for records without stored tokens, see <see cref="CostEstimate"/>.</summary>
    public long CorrectionInputTokens { get; init; }
    public long CorrectionOutputTokens { get; init; }
}

/// <summary>Cost estimate from the price list in the settings (Pricing).</summary>
public static class CostEstimate
{
    /// <summary>Estimate for older records without tokens: fixed correction prompt and tokens per word (measured 2026-12-18 on GPT-6 Luna).</summary>
    public const int PromptTokens = 455;
    public const double InputTokensPerWord = 1.5;
    public const double OutputTokensPerWord = 2;

    public static decimal Transcription(StatsSummary s, Settings.PricingSettings p) =>
        (decimal)(s.TranscribedAudio - s.MaiTranscribedAudio).TotalHours * p.TranscriptionPerAudioHour
        + (decimal)s.MaiTranscribedAudio.TotalHours * p.MaiTranscribePerAudioHour;

    public static decimal Correction(StatsSummary s, Settings.PricingSettings p) =>
        s.CorrectionInputTokens * p.CorrectionInputPerMillionTokens / 1_000_000m
        + s.CorrectionOutputTokens * p.CorrectionOutputPerMillionTokens / 1_000_000m;
}
