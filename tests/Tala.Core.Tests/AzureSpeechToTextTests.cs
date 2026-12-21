using Microsoft.CognitiveServices.Speech;
using Tala.Core.Providers;
using Tala.Core.Settings;
using Xunit;

namespace Tala.Core.Tests;

public sealed class AzureSpeechToTextTests
{
    private static AzureSpeechSettings Settings(SpeechModel model) =>
        new() { Key = "key", Region = "swedencentral", Language = "cs-CZ", Model = model };

    [Fact]
    public void Standard_model_sets_no_model_options()
    {
        var config = AzureSpeechToText.CreateConfig(Settings(SpeechModel.Standard));

        Assert.Equal("cs-CZ", config.SpeechRecognitionLanguage);
        Assert.Equal(OutputFormat.Detailed, config.OutputFormat);
        Assert.True(string.IsNullOrEmpty(config.Model));
    }

    [Fact]
    public void Mai_streaming_sets_the_model_and_keeps_the_locale()
    {
        var config = AzureSpeechToText.CreateConfig(Settings(SpeechModel.MaiTranscribeStreaming));

        Assert.Equal("mai-transcribe-2-streaming", config.Model);
        Assert.Equal("cs-CZ", config.SpeechRecognitionLanguage);
    }

    [Theory]
    [InlineData(SpeechModel.Standard, "AzureSpeech/cs-CZ")]
    [InlineData(SpeechModel.MaiTranscribeStreaming, "AzureSpeech/cs-CZ/mai-transcribe-2-streaming")]
    public void Name_shows_the_model(SpeechModel model, string expected) =>
        Assert.Equal(expected, new AzureSpeechToText(Settings(model)).Name);
}
