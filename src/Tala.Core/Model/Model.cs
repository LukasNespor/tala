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

/// <summary>Jeden diktát. Latence se měří od puštění klávesy.</summary>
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

    /// <summary>Text se ukládá jen při Stats.StoreText = true.</summary>
    public string? RawText { get; init; }

    /// <summary>Lexikální podoba přepisu, která šla do korekce (jen u poskytovatelů, kteří ji mají).</summary>
    public string? LexicalText { get; init; }
    public string? FinalText { get; init; }

    /// <summary>Tokeny korekce podle odpovědi API (null = korekce neproběhla nebo je starší záznam).</summary>
    public int? CorrectionInputTokens { get; init; }
    public int? CorrectionOutputTokens { get; init; }
}

public sealed record StatsSummary
{
    public int Sessions { get; init; }
    public int Words { get; init; }
    public TimeSpan DictationTime { get; init; }
    public double WordsPerMinute { get; init; }

    /// <summary>Odhad: čas psaní na klávesnici (TypingWpm) minus čas diktování a čekání na výsledek.</summary>
    public TimeSpan EstimatedTimeSaved { get; init; }

    public int? LatencyP50Ms { get; init; }
    public int? LatencyP95Ms { get; init; }
    public int Errors { get; init; }

    /// <summary>Všechen zvuk odeslaný do přepisu, i u prázdných a chybných diktátů (účtuje se taky).</summary>
    public TimeSpan TranscribedAudio { get; init; }

    /// <summary>Tokeny korekce. U záznamů bez uložených tokenů odhad, viz <see cref="CostEstimate"/>.</summary>
    public long CorrectionInputTokens { get; init; }
    public long CorrectionOutputTokens { get; init; }
}

/// <summary>Odhad nákladů podle ceníku v nastavení (Pricing).</summary>
public static class CostEstimate
{
    /// <summary>Odhad pro starší záznamy bez tokenů: pevný prompt korekce a tokeny na slovo (změřeno 2026-12-18 na GPT-6 Luna).</summary>
    public const int PromptTokens = 455;
    public const double InputTokensPerWord = 1.5;
    public const double OutputTokensPerWord = 2;

    public static decimal Transcription(StatsSummary s, Settings.PricingSettings p) =>
        (decimal)s.TranscribedAudio.TotalHours * p.TranscriptionPerAudioHour;

    public static decimal Correction(StatsSummary s, Settings.PricingSettings p) =>
        s.CorrectionInputTokens * p.CorrectionInputPerMillionTokens / 1_000_000m
        + s.CorrectionOutputTokens * p.CorrectionOutputPerMillionTokens / 1_000_000m;
}
