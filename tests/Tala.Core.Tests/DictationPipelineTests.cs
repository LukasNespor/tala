using Tala.Core.Abstractions;
using Tala.Core.Model;
using Tala.Core.Pipeline;
using Tala.Core.Settings;
using Tala.Core.Stats;
using Tala.Core.Text;
using Xunit;

namespace Tala.Core.Tests;

public class DictationPipelineTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly FakeAudio _audio = new();
    private readonly FakeInjector _injector = new();
    private readonly InMemoryStats _stats = new();
    private readonly TalaSettings _settings = new();

    private DictationPipeline Create(FakeStt stt, FakeCorrector? corrector = null) =>
        new(_audio, stt, corrector, _injector, _stats, _settings, _time);

    [Fact]
    public async Task Happy_path_injects_corrected_text_and_records_stats()
    {
        var stt = new FakeStt("hmm tak jako ahoj světe tady");
        var corrector = new FakeCorrector(_ => "Ahoj světe tady.");
        var pipeline = Create(stt, corrector);
        var states = new List<DictationState>();
        pipeline.StateChanged += (_, e) => states.Add(e.State);

        pipeline.BeginRecording();
        _audio.Emit([1, 2, 3, 4]);
        _time.Advance(TimeSpan.FromSeconds(2));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { "Ahoj světe tady. " }, _injector.Injected);
        Assert.Equal(new[] { DictationState.Recording, DictationState.Transcribing, DictationState.Correcting, DictationState.Done }, states);
        Assert.Equal(DictationState.Idle, pipeline.State);
        Assert.True(stt.Disposed);

        var s = Assert.Single(_stats.Saved);
        Assert.Equal(SessionStatus.Ok, s.Status);
        Assert.Equal(2000, s.AudioMs);
        Assert.Equal(6, s.WordsRaw);
        Assert.Equal(3, s.WordsFinal);
        Assert.Equal("fake-corrector", s.CorrectorModel);
        Assert.Equal(100, s.CorrectionInputTokens);
        Assert.Equal(20, s.CorrectionOutputTokens);
        Assert.Null(s.FinalText); // StoreText defaults to false
    }

    [Fact]
    public async Task Audio_buffered_before_session_is_ready_is_not_lost()
    {
        var stt = new FakeStt("text", startDelay: TimeSpan.FromMilliseconds(100));
        var pipeline = Create(stt);

        pipeline.BeginRecording();
        _audio.Emit([1, 2]);
        _audio.Emit([3, 4]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, stt.Received);
    }

    [Fact]
    public async Task Short_tap_is_discarded()
    {
        var stt = new FakeStt("nic");
        var pipeline = Create(stt);

        pipeline.BeginRecording();
        _audio.Emit([1, 2]);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        await pipeline.EndRecordingAsync();

        Assert.Empty(_injector.Injected);
        Assert.Empty(_stats.Saved);
        Assert.Equal(DictationState.Idle, pipeline.State);
        Assert.False(_audio.Running);
    }

    [Fact]
    public async Task Corrector_failure_falls_back_to_raw_transcript()
    {
        var pipeline = Create(new FakeStt("raw text bez korekce"), new FakeCorrector(_ => throw new HttpRequestException("503")));

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { "raw text bez korekce " }, _injector.Injected);
        var s = Assert.Single(_stats.Saved);
        Assert.Equal(SessionStatus.Ok, s.Status);
        Assert.Contains("503", s.Error);
    }

    [Fact]
    public async Task Correction_in_a_foreign_script_is_discarded()
    {
        var pipeline = Create(new FakeStt("chytlo to i když drmolim"), new FakeCorrector(_ => "Chytlo to, i když drmोलím."));
        var done = new List<string?>();
        pipeline.StateChanged += (_, e) => { if (e.State == DictationState.Done) done.Add(e.Detail); };

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { "chytlo to i když drmolim " }, _injector.Injected);
        Assert.Equal(new string?[] { "Pasted without correction" }, done);
        var s = Assert.Single(_stats.Saved);
        Assert.Equal(SessionStatus.Ok, s.Status);
        Assert.Contains("Devanagari", s.Error);
    }

    [Theory]
    [InlineData(InjectionResult.Pasted, null)]
    [InlineData(InjectionResult.CopiedToClipboard, "Copied to the clipboard")]
    public async Task Done_detail_reports_how_text_was_delivered(InjectionResult result, string? expected)
    {
        _injector.Result = result;
        var pipeline = Create(new FakeStt("ano"));
        var done = new List<string?>();
        pipeline.StateChanged += (_, e) => { if (e.State == DictationState.Done) done.Add(e.Detail); };

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { expected }, done);
        Assert.Equal(SessionStatus.Ok, Assert.Single(_stats.Saved).Status);
    }

    [Fact]
    public async Task Short_transcript_skips_correction()
    {
        var corrector = new FakeCorrector(t => t.ToUpperInvariant());
        var pipeline = Create(new FakeStt("ano"), corrector);

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(0, corrector.Calls);
        Assert.Equal(new[] { "ano " }, _injector.Injected);
    }

    [Fact]
    public async Task Without_corrector_the_display_form_is_pasted_and_no_correction_is_recorded()
    {
        var pipeline = Create(new FakeStt("Za 2. spustit testy.", lexical: "za druhé spustit testy"));
        var states = new List<DictationState>();
        pipeline.StateChanged += (_, e) => states.Add(e.State);
        DictationSession? session = null;
        pipeline.SessionCompleted += (_, s) => session = s;

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { "Za 2. spustit testy. " }, _injector.Injected);
        Assert.DoesNotContain(DictationState.Correcting, states);
        Assert.NotNull(session);
        Assert.Null(session.CorrectorModel);
        Assert.Null(session.CorrectionLatencyMs);
        Assert.Null(session.Error);
    }

    [Fact]
    public async Task Press_while_processing_is_ignored()
    {
        var pipeline = Create(new FakeStt("jedna dva tři"));

        pipeline.BeginRecording();
        _audio.Emit([1]);
        pipeline.BeginRecording(); // auto-repeat or a second press
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();
        await pipeline.EndRecordingAsync(); // release without a recording

        Assert.Single(_injector.Injected);
        Assert.Single(_stats.Saved);
    }

    [Fact]
    public async Task Corrector_gets_lexical_form_and_stats_store_it()
    {
        _settings.Stats.StoreText = true;
        var stt = new FakeStt("Za 2 spustit testy.", lexical: "za druhé spustit testy");
        var corrector = new FakeCorrector(_ => "Za druhé spustit testy.");
        var pipeline = Create(stt, corrector);

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { "za druhé spustit testy" }, corrector.Inputs);
        Assert.Equal(new[] { "Za druhé spustit testy. " }, _injector.Injected);
        var s = Assert.Single(_stats.Saved);
        Assert.Equal("Za 2 spustit testy.", s.RawText);
        Assert.Equal("za druhé spustit testy", s.LexicalText);
        Assert.Equal("Za druhé spustit testy.", s.FinalText);
    }

    [Fact]
    public async Task Corrector_failure_with_lexical_injects_display_form()
    {
        var stt = new FakeStt("Schůzka je v 9 hodin.", lexical: "schůzka je v devět hodin");
        var pipeline = Create(stt, new FakeCorrector(_ => throw new HttpRequestException("503")));

        pipeline.BeginRecording();
        _audio.Emit([1]);
        _time.Advance(TimeSpan.FromSeconds(1));
        await pipeline.EndRecordingAsync();

        Assert.Equal(new[] { "Schůzka je v 9 hodin. " }, _injector.Injected);
    }

    [Fact]
    public async Task Sqlite_adds_lexical_column_to_existing_database()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tala-test-{Guid.NewGuid():N}.db");
        try
        {
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    """
                    CREATE TABLE sessions (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, started_utc TEXT NOT NULL, audio_ms INTEGER NOT NULL,
                        stt_provider TEXT NOT NULL, corrector_model TEXT, words_raw INTEGER NOT NULL, words_final INTEGER NOT NULL,
                        stt_latency_ms INTEGER NOT NULL, correction_latency_ms INTEGER, total_latency_ms INTEGER NOT NULL,
                        status TEXT NOT NULL, error TEXT, raw_text TEXT, final_text TEXT);
                    """;
                cmd.ExecuteNonQuery();
            }

            var repo = new SqliteStatsRepository(path);
            await repo.SaveAsync(new DictationSession
            {
                StartedUtc = DateTimeOffset.UtcNow,
                AudioMs = 1000,
                SttProvider = "fake",
                Status = SessionStatus.Ok,
                RawText = "Za 2.",
                LexicalText = "za druhé",
            });

            var saved = Assert.Single(await repo.GetRecentAsync(10));
            Assert.Equal("za druhé", saved.LexicalText);

            // Deleting the text from history keeps the record in the statistics.
            await repo.ClearTextAsync(saved.Id);
            var cleared = Assert.Single(await repo.GetRecentAsync(10));
            Assert.Null(cleared.RawText);
            Assert.Null(cleared.LexicalText);
            Assert.Null(cleared.FinalText);
            Assert.Equal(1000, cleared.AudioMs);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Summary_counts_costs_with_estimate_for_rows_without_tokens()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tala-cost-{Guid.NewGuid():N}.db");
        try
        {
            var repo = new SqliteStatsRepository(path);
            var now = DateTimeOffset.UtcNow;
            // Correction with tokens from the API.
            await repo.SaveAsync(new DictationSession
            {
                StartedUtc = now, AudioMs = 60_000, SttProvider = "fake", Status = SessionStatus.Ok,
                WordsRaw = 10, WordsFinal = 10, CorrectionLatencyMs = 500, CorrectionInputTokens = 480, CorrectionOutputTokens = 25,
            });
            // Older record with correction but without tokens: estimate from words.
            await repo.SaveAsync(new DictationSession
            {
                StartedUtc = now, AudioMs = 60_000, SttProvider = "fake", Status = SessionStatus.Ok,
                WordsRaw = 10, WordsFinal = 10, CorrectionLatencyMs = 500,
            });
            // Empty dictation: transcription is billed, correction is not.
            await repo.SaveAsync(new DictationSession
            {
                StartedUtc = now, AudioMs = 60_000, SttProvider = "fake", Status = SessionStatus.Empty,
            });

            var summary = await repo.GetSummaryAsync(null, 40);

            Assert.Equal(TimeSpan.FromMinutes(3), summary.TranscribedAudio);
            Assert.Equal(480 + 455 + 15, summary.CorrectionInputTokens);
            Assert.Equal(25 + 20, summary.CorrectionOutputTokens);

            var pricing = new PricingSettings();
            Assert.Equal(0.05m, CostEstimate.Transcription(summary, pricing));
            Assert.Equal((950 * 0.10m + 45 * 0.50m) / 1_000_000m, CostEstimate.Correction(summary, pricing));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Transcription_cost_uses_the_price_of_each_model()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tala-cost-model-{Guid.NewGuid():N}.db");
        try
        {
            var repo = new SqliteStatsRepository(path);
            var now = DateTimeOffset.UtcNow;
            await repo.SaveAsync(new DictationSession
            {
                StartedUtc = now, AudioMs = 3_600_000, SttProvider = "AzureSpeech/cs-CZ", Status = SessionStatus.Ok,
            });
            await repo.SaveAsync(new DictationSession
            {
                StartedUtc = now, AudioMs = 1_800_000, SttProvider = "AzureSpeech/cs-CZ/mai-transcribe-2-streaming", Status = SessionStatus.Ok,
            });

            var summary = await repo.GetSummaryAsync(null, 40);

            Assert.Equal(TimeSpan.FromMinutes(90), summary.TranscribedAudio);
            Assert.Equal(TimeSpan.FromMinutes(30), summary.MaiTranscribedAudio);
            var pricing = new PricingSettings { TranscriptionPerAudioHour = 1.00m, MaiTranscribePerAudioHour = 0.50m };
            Assert.Equal(1.25m, CostEstimate.Transcription(summary, pricing));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("  ", 0)]
    [InlineData("Ahoj, světe!", 2)]
    [InlineData("a - b", 2)]
    [InlineData("Logic Apps 2.0 běží", 4)]
    public void Word_counter(string text, int expected) => Assert.Equal(expected, WordCounter.Count(text));

    [Fact]
    public void Percentile_nearest_rank()
    {
        int[] data = [100, 200, 300, 400, 500, 600, 700, 800, 900, 1000];
        Assert.Equal(500, SqliteStatsRepository.Percentile(data, 0.50));
        Assert.Equal(1000, SqliteStatsRepository.Percentile(data, 0.95));
        Assert.Null(SqliteStatsRepository.Percentile([], 0.5));
    }
}
