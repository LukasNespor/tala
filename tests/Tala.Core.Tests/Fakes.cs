using Tala.Core.Abstractions;
using Tala.Core.Model;
using Tala.Core.Stats;

namespace Tala.Core.Tests;

internal sealed class ManualTimeProvider : TimeProvider
{
    private long _ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero).AddTicks(GetTimestamp());
    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

internal sealed class FakeAudio : IAudioCapture
{
    public AudioFormat Format => AudioFormat.Pcm16kMono;
    public event EventHandler<AudioDataEventArgs>? DataAvailable;
    public bool Running { get; private set; }
    public void Start() => Running = true;
    public Task StopAsync() { Running = false; return Task.CompletedTask; }
    public void Emit(byte[] data) => DataAvailable?.Invoke(this, new AudioDataEventArgs(data, 0.5f));
    public void Dispose() { }
}

internal sealed class FakeStt(string result, TimeSpan? startDelay = null, string? lexical = null) : ISpeechToText
{
    public string Name => "fake-stt";
    public string Result { get; } = result;
    public string? Lexical { get; } = lexical;
    public List<byte> Received { get; } = [];
    public bool Disposed { get; private set; }

    public async Task<ITranscriptionSession> StartSessionAsync(AudioFormat format, CancellationToken ct)
    {
        if (startDelay is { } d) await Task.Delay(d, ct);
        return new Session(this);
    }

    private sealed class Session(FakeStt owner) : ITranscriptionSession
    {
        public void PushAudio(ReadOnlySpan<byte> pcm) { lock (owner.Received) owner.Received.AddRange(pcm.ToArray()); }
        public Task<Transcript> CompleteAsync(CancellationToken ct) =>
            Task.FromResult(owner.Received.Count > 0 ? new Transcript(owner.Result, owner.Lexical) : Transcript.Empty);
        public ValueTask DisposeAsync() { owner.Disposed = true; return ValueTask.CompletedTask; }
    }
}

internal sealed class FakeCorrector(Func<string, string> transform) : ITextCorrector
{
    public string Name => "fake-corrector";
    public int Calls { get; private set; }
    public List<string> Inputs { get; } = [];
    public Task<Correction> CorrectAsync(string transcript, CancellationToken ct)
    {
        Calls++;
        Inputs.Add(transcript);
        return Task.FromResult(new Correction(transform(transcript), InputTokens: 100, OutputTokens: 20));
    }
}

internal sealed class FakeInjector : ITextInjector
{
    public List<string> Injected { get; } = [];
    public InjectionResult Result { get; set; } = InjectionResult.Pasted;
    public Task<InjectionResult> InjectAsync(string text, CancellationToken ct) { Injected.Add(text); return Task.FromResult(Result); }
}

internal sealed class InMemoryStats : IStatsRepository
{
    public List<DictationSession> Saved { get; } = [];
    public Task SaveAsync(DictationSession session, CancellationToken ct = default) { Saved.Add(session); return Task.CompletedTask; }
    public Task<StatsSummary> GetSummaryAsync(DateTimeOffset? fromUtc, int typingWpm, CancellationToken ct = default) => Task.FromResult(new StatsSummary());
    public Task<IReadOnlyList<DictationSession>> GetRecentAsync(int count, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DictationSession>>(Saved);
    public Task ClearTextAsync(long id, CancellationToken ct = default) => Task.CompletedTask;
}
