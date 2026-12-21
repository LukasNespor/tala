using System.Text;
using System.Text.Json;
using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;
using Tala.Core.Abstractions;
using Tala.Core.Settings;

namespace Tala.Core.Providers;

/// <summary>
/// Streaming transcription with Azure Speech (continuous recognition).
/// Sentences are recognized while speaking; after key release only the last segment is finished.
/// </summary>
public sealed class AzureSpeechToText(AzureSpeechSettings settings) : ISpeechToText
{
    /// <summary>Includes the model, so Diagnostics and statistics show which one transcribed a dictation.</summary>
    public string Name => settings.Model == SpeechModel.Standard
        ? $"AzureSpeech/{settings.Language}"
        : $"AzureSpeech/{settings.Language}/{ModelId(settings.Model)}";

    /// <summary>Model name as the service knows it.</summary>
    internal static string ModelId(SpeechModel model) => model switch
    {
        SpeechModel.MaiTranscribeStreaming => "mai-transcribe-2-streaming",
        _ => "standard",
    };

    internal static SpeechConfig CreateConfig(AzureSpeechSettings settings)
    {
        var config = SpeechConfig.FromSubscription(settings.Key, settings.Region);
        // MAI-Transcribe is multilingual but uses the locale as a strong hint: with en-US, Czech speech that starts
        // in English came out in English (measured 2026-12-21). Without a locale the SDK would send en-US.
        config.SpeechRecognitionLanguage = settings.Language;
        // Detailed for the lexical form (NBest[0].Lexical) that correction receives.
        config.OutputFormat = OutputFormat.Detailed;

        if (settings.Model == SpeechModel.MaiTranscribeStreaming)
            config.Model = ModelId(SpeechModel.MaiTranscribeStreaming);
        return config;
    }

    public async Task<ITranscriptionSession> StartSessionAsync(AudioFormat format, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.Key))
            throw new InvalidOperationException("AzureSpeech.Key is missing in settings.json.");

        var config = CreateConfig(settings);

        var streamFormat = AudioStreamFormat.GetWaveFormatPCM(
            (uint)format.SampleRate, (byte)format.BitsPerSample, (byte)format.Channels);
        var push = AudioInputStream.CreatePushStream(streamFormat);
        var audioConfig = AudioConfig.FromStreamInput(push);
        var recognizer = new SpeechRecognizer(config, audioConfig);

        if (settings.PhraseList.Count > 0)
        {
            var phrases = PhraseListGrammar.FromRecognizer(recognizer);
            foreach (var p in settings.PhraseList)
                phrases.AddPhrase(p);
        }

        var session = new Session(recognizer, push, audioConfig);
        await recognizer.StartContinuousRecognitionAsync().WaitAsync(ct);
        return session;
    }

    private sealed class Session : ITranscriptionSession
    {
        private readonly SpeechRecognizer _recognizer;
        private readonly PushAudioInputStream _push;
        private readonly AudioConfig _audioConfig;
        private readonly StringBuilder _display = new();
        private readonly StringBuilder _lexical = new();
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? _error;

        public Session(SpeechRecognizer recognizer, PushAudioInputStream push, AudioConfig audioConfig)
        {
            _recognizer = recognizer;
            _push = push;
            _audioConfig = audioConfig;

            _recognizer.Recognized += (_, e) =>
            {
                if (e.Result.Reason != ResultReason.RecognizedSpeech || string.IsNullOrWhiteSpace(e.Result.Text))
                    return;

                var lexical = ReadLexical(e.Result);
                lock (_display)
                {
                    Append(_display, e.Result.Text);
                    // A segment without a lexical form must not disappear from correction; its Display is used instead.
                    Append(_lexical, lexical ?? e.Result.Text);
                }
            };

            _recognizer.Canceled += (_, e) =>
            {
                if (e.Reason == CancellationReason.Error)
                    _error = $"{e.ErrorCode}: {e.ErrorDetails}";
                _stopped.TrySetResult();
            };

            _recognizer.SessionStopped += (_, _) => _stopped.TrySetResult();
        }

        public void PushAudio(ReadOnlySpan<byte> pcm) => _push.Write(pcm.ToArray());

        public async Task<Transcript> CompleteAsync(CancellationToken ct)
        {
            // Closing the push stream = end of audio. The SDK finishes recognition and raises SessionStopped.
            _push.Close();
            await _stopped.Task.WaitAsync(ct);
            await _recognizer.StopContinuousRecognitionAsync();

            if (_error is not null)
                throw new InvalidOperationException($"Azure Speech: {_error}");

            lock (_display)
                return new Transcript(_display.ToString(), _lexical.ToString());
        }

        private static void Append(StringBuilder sb, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(text.Trim());
        }

        /// <summary>Lexical form from the detailed JSON result. Returns null when missing, and correction gets Display.</summary>
        private static string? ReadLexical(SpeechRecognitionResult result)
        {
            var json = result.Properties.GetProperty(PropertyId.SpeechServiceResponse_JsonResult);
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("NBest", out var nbest)
                       && nbest.ValueKind == JsonValueKind.Array
                       && nbest.GetArrayLength() > 0
                       && nbest[0].TryGetProperty("Lexical", out var lex)
                    ? lex.GetString()
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public ValueTask DisposeAsync()
        {
            _recognizer.Dispose();
            _audioConfig.Dispose();
            _push.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
