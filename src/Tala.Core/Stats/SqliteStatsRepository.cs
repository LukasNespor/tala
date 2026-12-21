using System.Globalization;
using Microsoft.Data.Sqlite;
using Tala.Core.Abstractions;
using Tala.Core.Model;

namespace Tala.Core.Stats;

public sealed class SqliteStatsRepository : IStatsRepository
{
    private const string Schema =
        """
        CREATE TABLE IF NOT EXISTS sessions (
            id                     INTEGER PRIMARY KEY AUTOINCREMENT,
            started_utc            TEXT    NOT NULL,  -- ISO 8601 UTC
            audio_ms               INTEGER NOT NULL,  -- how long the key was held
            stt_provider           TEXT    NOT NULL,
            corrector_model        TEXT,
            words_raw              INTEGER NOT NULL,
            words_final            INTEGER NOT NULL,
            stt_latency_ms         INTEGER NOT NULL,  -- from key release to transcript
            correction_latency_ms  INTEGER,
            total_latency_ms       INTEGER NOT NULL,  -- from key release to paste
            status                 TEXT    NOT NULL,  -- Ok | Empty | Error
            error                  TEXT,
            raw_text               TEXT,
            final_text             TEXT,
            lexical_text           TEXT,              -- correction input (lexical form of the transcript)
            correction_input_tokens  INTEGER,         -- from the API response, NULL for older records
            correction_output_tokens INTEGER
        );
        CREATE INDEX IF NOT EXISTS ix_sessions_started ON sessions(started_utc);
        """;

    private readonly string _connectionString;

    public SqliteStatsRepository(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString();

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = Schema;
        cmd.ExecuteNonQuery();
        Migrate(conn);
    }

    /// <summary>Adds columns that were introduced after the database was created.</summary>
    private static void Migrate(SqliteConnection conn)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = conn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(sessions);";
            using var r = info.ExecuteReader();
            while (r.Read())
                columns.Add(r.GetString(1));
        }

        foreach (var (column, type) in new[]
                 {
                     ("lexical_text", "TEXT"),
                     ("correction_input_tokens", "INTEGER"),
                     ("correction_output_tokens", "INTEGER"),
                 })
        {
            if (columns.Contains(column))
                continue;
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE sessions ADD COLUMN {column} {type};";
            alter.ExecuteNonQuery();
        }
    }

    public async Task SaveAsync(DictationSession s, CancellationToken ct = default)
    {
        await using var conn = Open();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            INSERT INTO sessions (started_utc, audio_ms, stt_provider, corrector_model, words_raw, words_final,
                                  stt_latency_ms, correction_latency_ms, total_latency_ms, status, error, raw_text, final_text, lexical_text,
                                  correction_input_tokens, correction_output_tokens)
            VALUES ($started, $audio, $stt, $corr, $wr, $wf, $sttLat, $corrLat, $total, $status, $error, $raw, $final, $lexical,
                    $inTok, $outTok);
            """;
        cmd.Parameters.AddWithValue("$started", s.StartedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$audio", s.AudioMs);
        cmd.Parameters.AddWithValue("$stt", s.SttProvider);
        cmd.Parameters.AddWithValue("$corr", (object?)s.CorrectorModel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$wr", s.WordsRaw);
        cmd.Parameters.AddWithValue("$wf", s.WordsFinal);
        cmd.Parameters.AddWithValue("$sttLat", s.SttLatencyMs);
        cmd.Parameters.AddWithValue("$corrLat", (object?)s.CorrectionLatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$total", s.TotalLatencyMs);
        cmd.Parameters.AddWithValue("$status", s.Status.ToString());
        cmd.Parameters.AddWithValue("$error", (object?)s.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$raw", (object?)s.RawText ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$final", (object?)s.FinalText ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lexical", (object?)s.LexicalText ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$inTok", (object?)s.CorrectionInputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outTok", (object?)s.CorrectionOutputTokens ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<StatsSummary> GetSummaryAsync(DateTimeOffset? fromUtc, int typingWpm, CancellationToken ct = default)
    {
        await using var conn = Open();
        var from = (fromUtc ?? DateTimeOffset.MinValue).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

        int sessions = 0, words = 0, errors = 0;
        long audioMs = 0, waitMs = 0, transcribedMs = 0, maiMs = 0, inputTokens = 0, outputTokens = 0;

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT
                    COALESCE(SUM(CASE WHEN status = 'Ok' THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN status = 'Ok' THEN words_final ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN status = 'Ok' THEN audio_ms ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN status = 'Ok' THEN total_latency_ms ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN status = 'Error' THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(audio_ms), 0),
                    COALESCE(SUM(CASE
                        WHEN correction_input_tokens IS NOT NULL THEN correction_input_tokens
                        WHEN correction_latency_ms IS NOT NULL THEN $promptTokens + words_raw * $inPerWord
                        ELSE 0 END), 0),
                    COALESCE(SUM(CASE
                        WHEN correction_output_tokens IS NOT NULL THEN correction_output_tokens
                        WHEN correction_latency_ms IS NOT NULL THEN words_final * $outPerWord
                        ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN stt_provider LIKE $maiProvider THEN audio_ms ELSE 0 END), 0)
                FROM sessions
                WHERE started_utc >= $from;
                """;
            cmd.Parameters.AddWithValue("$from", from);
            // The provider name ends with the model id (see AzureSpeechToText.Name).
            cmd.Parameters.AddWithValue("$maiProvider", "%/" + Providers.AzureSpeechToText.ModelId(Settings.SpeechModel.MaiTranscribeStreaming));
            // Older records without tokens: estimate from the word count.
            cmd.Parameters.AddWithValue("$promptTokens", CostEstimate.PromptTokens);
            cmd.Parameters.AddWithValue("$inPerWord", CostEstimate.InputTokensPerWord);
            cmd.Parameters.AddWithValue("$outPerWord", CostEstimate.OutputTokensPerWord);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                sessions = r.GetInt32(0);
                words = r.GetInt32(1);
                audioMs = r.GetInt64(2);
                waitMs = r.GetInt64(3);
                errors = r.GetInt32(4);
                transcribedMs = r.GetInt64(5);
                inputTokens = (long)Math.Round(r.GetDouble(6));
                outputTokens = (long)Math.Round(r.GetDouble(7));
                maiMs = r.GetInt64(8);
            }
        }

        var latencies = new List<int>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT total_latency_ms FROM sessions WHERE status = 'Ok' AND started_utc >= $from ORDER BY total_latency_ms;";
            cmd.Parameters.AddWithValue("$from", from);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                latencies.Add(r.GetInt32(0));
        }

        var dictation = TimeSpan.FromMilliseconds(audioMs);
        var typing = typingWpm > 0 ? TimeSpan.FromMinutes((double)words / typingWpm) : TimeSpan.Zero;
        var saved = typing - dictation - TimeSpan.FromMilliseconds(waitMs);

        return new StatsSummary
        {
            Sessions = sessions,
            Words = words,
            DictationTime = dictation,
            WordsPerMinute = dictation.TotalMinutes > 0 ? words / dictation.TotalMinutes : 0,
            EstimatedTimeSaved = saved,
            LatencyP50Ms = Percentile(latencies, 0.50),
            LatencyP95Ms = Percentile(latencies, 0.95),
            Errors = errors,
            TranscribedAudio = TimeSpan.FromMilliseconds(transcribedMs),
            MaiTranscribedAudio = TimeSpan.FromMilliseconds(maiMs),
            CorrectionInputTokens = inputTokens,
            CorrectionOutputTokens = outputTokens,
        };
    }

    public async Task<IReadOnlyList<DictationSession>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        await using var conn = Open();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT id, started_utc, audio_ms, stt_provider, corrector_model, words_raw, words_final,
                   stt_latency_ms, correction_latency_ms, total_latency_ms, status, error, raw_text, final_text, lexical_text,
                   correction_input_tokens, correction_output_tokens
            FROM sessions ORDER BY id DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$n", count);

        var list = new List<DictationSession>(count);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new DictationSession
            {
                Id = r.GetInt64(0),
                StartedUtc = DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                AudioMs = r.GetInt32(2),
                SttProvider = r.GetString(3),
                CorrectorModel = r.IsDBNull(4) ? null : r.GetString(4),
                WordsRaw = r.GetInt32(5),
                WordsFinal = r.GetInt32(6),
                SttLatencyMs = r.GetInt32(7),
                CorrectionLatencyMs = r.IsDBNull(8) ? null : r.GetInt32(8),
                TotalLatencyMs = r.GetInt32(9),
                Status = Enum.Parse<SessionStatus>(r.GetString(10)),
                Error = r.IsDBNull(11) ? null : r.GetString(11),
                RawText = r.IsDBNull(12) ? null : r.GetString(12),
                FinalText = r.IsDBNull(13) ? null : r.GetString(13),
                LexicalText = r.IsDBNull(14) ? null : r.GetString(14),
                CorrectionInputTokens = r.IsDBNull(15) ? null : r.GetInt32(15),
                CorrectionOutputTokens = r.IsDBNull(16) ? null : r.GetInt32(16),
            });
        }
        return list;
    }

    public async Task ClearTextAsync(long id, CancellationToken ct = default)
    {
        await using var conn = Open();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE sessions SET raw_text = NULL, lexical_text = NULL, final_text = NULL WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    internal static int? Percentile(IReadOnlyList<int> sorted, double p)
    {
        if (sorted.Count == 0) return null;
        var rank = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Count - 1)];
    }
}
