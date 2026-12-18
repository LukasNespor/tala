using System.Threading.Channels;
using Tala.Core.Abstractions;
using Tala.Core.Model;
using Tala.Core.Settings;
using Tala.Core.Text;

namespace Tala.Core.Pipeline;

/// <summary>
/// Push-to-talk pipeline: stisk → nahrávání (audio teče do STT už během držení klávesy),
/// puštění → finální přepis → korekce → vložení → statistiky.
/// Nezávisí na UI, volání BeginRecording/EndRecordingAsync může přijít z libovolného vlákna.
/// Události se vyvolávají na vlákně, kde zrovna pipeline běží. UI si je musí přehodit na svůj dispatcher.
/// </summary>
public sealed class DictationPipeline : IDisposable
{
    private readonly IAudioCapture _audio;
    private readonly ISpeechToText _stt;
    private readonly ITextCorrector? _corrector;
    private readonly ITextInjector _injector;
    private readonly IStatsRepository _stats;
    private readonly TalaSettings _settings;
    private readonly TimeProvider _time;

    private readonly Lock _gate = new();
    private DictationState _state = DictationState.Idle;
    private Recording? _current;
    private volatile Recording? _capturing;

    public DictationPipeline(
        IAudioCapture audio,
        ISpeechToText stt,
        ITextCorrector? corrector,
        ITextInjector injector,
        IStatsRepository stats,
        TalaSettings settings,
        TimeProvider? time = null)
    {
        _audio = audio;
        _stt = stt;
        _corrector = corrector;
        _injector = injector;
        _stats = stats;
        _settings = settings;
        _time = time ?? TimeProvider.System;

        _audio.DataAvailable += OnAudioData;
    }

    public DictationState State
    {
        get { lock (_gate) return _state; }
    }

    public event EventHandler<DictationStateChangedEventArgs>? StateChanged;
    public event EventHandler<DictationSession>? SessionCompleted;

    /// <summary>Stisk klávesy. Ignoruje se, pokud se ještě zpracovává předchozí diktát.</summary>
    public void BeginRecording()
    {
        Recording rec;
        lock (_gate)
        {
            if (_state != DictationState.Idle)
                return;

            rec = new Recording(_time.GetUtcNow(), _time.GetTimestamp());
            _current = rec;
            _state = DictationState.Recording;
        }

        // Audio se začne bufferovat okamžitě. Spojení s STT se navazuje paralelně
        // a nahromaděné audio se do něj dopumpuje, jakmile je připravené.
        rec.SessionTask = StartSessionAndPumpAsync(rec);
        _capturing = rec;
        _audio.Start();
        Raise(DictationState.Recording);
    }

    /// <summary>Puštění klávesy.</summary>
    public async Task EndRecordingAsync()
    {
        Recording rec;
        lock (_gate)
        {
            if (_state != DictationState.Recording || _current is null)
                return;

            rec = _current;
            _current = null;
            _state = DictationState.Transcribing;
        }

        var releasedAt = _time.GetTimestamp();

        try
        {
            await _audio.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
            // Zařízení nepotvrdilo zastavení, pokračujeme s tím, co dorazilo.
        }
        _capturing = null;
        rec.Audio.Writer.TryComplete();

        var audioMs = (int)_time.GetElapsedTime(rec.StartedTimestamp, releasedAt).TotalMilliseconds;

        if (audioMs < _settings.MinRecordingMs)
        {
            await rec.Cts.CancelAsync();
            await DisposeSessionQuietlyAsync(rec);
            SetIdle();
            Raise(DictationState.Idle);
            return;
        }

        Raise(DictationState.Transcribing);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_settings.ProcessingTimeoutSeconds));
        var ct = timeout.Token;

        string raw = "", final = "";
        string? lexical = null;
        int sttMs = 0;
        int? corrMs = null;
        int? inputTokens = null, outputTokens = null;
        string? error = null;
        var status = SessionStatus.Ok;

        try
        {
            await using (var session = await rec.SessionTask!.WaitAsync(ct))
            {
                var transcript = await session.CompleteAsync(ct);
                raw = transcript.Display.Trim();
                lexical = transcript.Lexical?.Trim();
            }
            sttMs = ElapsedMs(releasedAt);

            if (raw.Length == 0)
            {
                status = SessionStatus.Empty;
                Raise(DictationState.Done, "Nic nerozpoznáno");
            }
            else
            {
                final = raw;

                if (_corrector is not null && WordCounter.Count(raw) >= _settings.Correction.MinWords)
                {
                    Raise(DictationState.Correcting);
                    var corrStart = _time.GetTimestamp();
                    try
                    {
                        // Korekce dostává lexikální podobu (čísla slovy, správné tvary) a sama rozhodne,
                        // co napsat číslicemi. Když selže, vloží se Display, který má aspoň interpunkci.
                        var input = string.IsNullOrWhiteSpace(lexical) ? raw : lexical;
                        var correction = await _corrector.CorrectAsync(input, ct);
                        inputTokens = correction.InputTokens;
                        outputTokens = correction.OutputTokens;
                        var corrected = correction.Text.Trim();
                        if (corrected.Length > 0)
                            final = corrected;
                    }
                    catch (Exception ex) when (!timeout.IsCancellationRequested)
                    {
                        // Korekce je nadstavba. Když selže, vloží se surový přepis a chyba se jen zaznamená.
                        error = $"Korekce selhala: {ex.Message}";
                    }
                    corrMs = ElapsedMs(corrStart);
                }

                var toInject = _settings.Injection.AppendTrailingSpace ? final + " " : final;
                await _injector.InjectAsync(toInject, ct);
                Raise(DictationState.Done, error is null ? null : "Vloženo bez korekce");
            }
        }
        catch (Exception ex)
        {
            status = SessionStatus.Error;
            error = timeout.IsCancellationRequested ? "Vypršel časový limit zpracování" : ex.Message;
            Raise(DictationState.Error, error);
        }
        finally
        {
            rec.Cts.Dispose();
            SetIdle();
        }

        var storeText = _settings.Stats.StoreText;
        var record = new DictationSession
        {
            StartedUtc = rec.StartedUtc,
            AudioMs = audioMs,
            SttProvider = _stt.Name,
            CorrectorModel = corrMs is null ? null : _corrector?.Name,
            WordsRaw = WordCounter.Count(raw),
            WordsFinal = WordCounter.Count(final),
            SttLatencyMs = sttMs,
            CorrectionLatencyMs = corrMs,
            TotalLatencyMs = ElapsedMs(releasedAt),
            Status = status,
            Error = error,
            RawText = storeText ? raw : null,
            LexicalText = storeText ? lexical : null,
            FinalText = storeText ? final : null,
            CorrectionInputTokens = inputTokens,
            CorrectionOutputTokens = outputTokens,
        };

        try
        {
            await _stats.SaveAsync(record);
        }
        catch
        {
            // Statistiky nesmí shodit diktování.
        }

        SessionCompleted?.Invoke(this, record);
    }

    private async Task<ITranscriptionSession> StartSessionAndPumpAsync(Recording rec)
    {
        // Vlastní vlákno, ať se navázání spojení neprovádí synchronně ve volajícím (hook callback).
        await Task.Yield();

        var session = await _stt.StartSessionAsync(_audio.Format, rec.Cts.Token);
        try
        {
            await foreach (var chunk in rec.Audio.Reader.ReadAllAsync(rec.Cts.Token))
                session.PushAudio(chunk);

            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    private void OnAudioData(object? sender, AudioDataEventArgs e)
    {
        var rec = _capturing;

        // Buffer z capture zařízení se recykluje, proto kopie.
        rec?.Audio.Writer.TryWrite(e.Data.ToArray());
    }

    private static async Task DisposeSessionQuietlyAsync(Recording rec)
    {
        try
        {
            if (rec.SessionTask is not null)
                await (await rec.SessionTask).DisposeAsync();
        }
        catch
        {
            // Zrušená session, chyby nás nezajímají.
        }
        finally
        {
            rec.Cts.Dispose();
        }
    }

    private int ElapsedMs(long fromTimestamp) =>
        (int)_time.GetElapsedTime(fromTimestamp).TotalMilliseconds;

    private void SetIdle()
    {
        lock (_gate) _state = DictationState.Idle;
    }

    private void Raise(DictationState state, string? detail = null) =>
        StateChanged?.Invoke(this, new DictationStateChangedEventArgs(state, detail));

    public void Dispose() => _audio.DataAvailable -= OnAudioData;

    private sealed class Recording(DateTimeOffset startedUtc, long startedTimestamp)
    {
        public DateTimeOffset StartedUtc { get; } = startedUtc;
        public long StartedTimestamp { get; } = startedTimestamp;
        public Channel<byte[]> Audio { get; } = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        public CancellationTokenSource Cts { get; } = new();
        public Task<ITranscriptionSession>? SessionTask { get; set; }
    }
}
