using Tala.Core.Abstractions;
using Tala.Core.Settings;
using Xunit;

namespace Tala.Core.Tests;

public sealed class EditableSettingsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tala-editable-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_path);

    private sealed class PrefixProtector : ISecretProtector
    {
        public string Scheme => "test";
        public string Protect(string plainText) => "enc-" + plainText;
        public string Unprotect(string protectedText) => protectedText["enc-".Length..];
    }

    [Fact]
    public void Save_writes_values_and_keeps_rest_of_file()
    {
        File.WriteAllText(_path, """{ "Correction": { "MinWords": 7 }, "AzureSpeech": { "Language": "en-US" } }""");
        var edited = new EditableSettings("https://x.openai.azure.com/", "secret", "swedencentral", "de-DE", SpeechModel.MaiTranscribeStreaming,
            ["Dataverse", "Entra ID"], "Oprav text.\r\nVrať jen text.\r\n", "Oprav hotový text.", ["Ctrl", "Win"], false);

        edited.Save(new PrefixProtector(), _path);

        var loaded = SettingsStore.Load(_path);
        Assert.Equal("https://x.openai.azure.com", loaded.AzureOpenAi.Endpoint);
        Assert.Equal("test:enc-secret", loaded.AzureOpenAi.ApiKey);
        Assert.Equal("test:enc-secret", loaded.AzureSpeech.Key);
        Assert.Equal(["Dataverse", "Entra ID"], loaded.AzureSpeech.PhraseList);
        Assert.Equal(["Ctrl", "Win"], loaded.Hotkey.Keys);
        Assert.Equal(7, loaded.Correction.MinWords);
        Assert.Equal("Oprav text.\nVrať jen text.", loaded.Correction.SystemPrompt);
        Assert.Equal("Oprav hotový text.", loaded.Correction.MaiTranscribeSystemPrompt);
        Assert.Equal("Oprav hotový text.", loaded.Correction.PromptFor(SpeechModel.MaiTranscribeStreaming));
        Assert.Equal("de-DE", loaded.AzureSpeech.Language);
        Assert.Equal(SpeechModel.MaiTranscribeStreaming, loaded.AzureSpeech.Model);

        SettingsStore.UnprotectSecrets(loaded, new PrefixProtector(), _path);
        Assert.Equal("secret", loaded.AzureSpeech.Key);
        Assert.Empty(EditableSettings.MissingForDictation(loaded));
    }

    [Fact]
    public void Empty_key_keeps_stored_key()
    {
        File.WriteAllText(_path, """{ "AzureOpenAi": { "ApiKey": "dpapi:enc-old" }, "AzureSpeech": { "Key": "dpapi:enc-old" } }""");

        new EditableSettings("https://x.openai.azure.com", null, "swedencentral", "cs-CZ", SpeechModel.Standard, [], "", "", ["Ctrl", "Alt"], false)
            .Save(new PrefixProtector(), _path);

        Assert.Equal("dpapi:enc-old", SettingsStore.Load(_path).AzureOpenAi.ApiKey);
    }

    [Fact]
    public void Validate_reports_bad_values()
    {
        var bad = new EditableSettings("http://x", null, "sweden central", "czech", SpeechModel.Standard, [], "", "", ["Ctrl", "Nesmysl"], false);
        Assert.Equal(4, bad.Validate().Count);

        var good = new EditableSettings("https://x.openai.azure.com", null, "swedencentral", "sr-Latn-RS", SpeechModel.MaiTranscribeStreaming, [], "", "", ["RCtrl"], true);
        Assert.Empty(good.Validate());
    }

    [Theory]
    [InlineData("")]
    [InlineData("default")]
    public void Default_or_empty_prompt_is_not_stored(string prompt)
    {
        File.WriteAllText(_path,
            """{ "Correction": { "SystemPrompt": "Starý prompt.", "MaiTranscribeSystemPrompt": "Starý MAI prompt." }, "AzureSpeech": { "Model": "MaiTranscribeStreaming" } }""");
        static string AsTyped(string p) => p.Replace("\r\n", "\n").Replace("\n", "\r\n");
        var standard = prompt == "default" ? AsTyped(DefaultPrompts.Correction) : prompt;
        var mai = prompt == "default" ? AsTyped(DefaultPrompts.CorrectionFormatted) : prompt;

        new EditableSettings("https://x.openai.azure.com", null, "swedencentral", "cs-CZ", SpeechModel.Standard, [], standard, mai, ["Ctrl", "Alt"], false)
            .Save(new PrefixProtector(), _path);

        Assert.DoesNotContain("Correction", File.ReadAllText(_path));
        Assert.DoesNotContain("Model", File.ReadAllText(_path));
        var loaded = SettingsStore.Load(_path);
        Assert.True(EditableSettings.IsDefaultPrompt(loaded.Correction.SystemPrompt, SpeechModel.Standard));
        Assert.True(EditableSettings.IsDefaultPrompt(loaded.Correction.MaiTranscribeSystemPrompt, SpeechModel.MaiTranscribeStreaming));
    }

    [Fact]
    public void Fresh_settings_report_missing_key_and_endpoint()
    {
        var missing = EditableSettings.MissingForDictation(new TalaSettings());
        Assert.Contains("The API key is missing.", missing);
        Assert.Contains("The Azure OpenAI endpoint is missing.", missing);
    }

    [Fact]
    public void Correction_toggle_stores_only_off_and_keeps_rest_of_section()
    {
        SettingsStore.SaveCorrectionEnabled(false, _path);
        Assert.False(SettingsStore.Load(_path).Correction.Enabled);
        SettingsStore.SaveCorrectionEnabled(true, _path);
        Assert.DoesNotContain("Correction", File.ReadAllText(_path));

        File.WriteAllText(_path, """{ "Correction": { "MinWords": 7, "Enabled": false } }""");
        SettingsStore.SaveCorrectionEnabled(true, _path);
        var loaded = SettingsStore.Load(_path);
        Assert.True(loaded.Correction.Enabled);
        Assert.Equal(7, loaded.Correction.MinWords);
    }

    [Fact]
    public void Without_correction_the_endpoint_is_not_needed()
    {
        var edited = new EditableSettings("", "secret", "swedencentral", "cs-CZ", SpeechModel.Standard, [], "", "", ["Ctrl", "Alt"], false);
        Assert.NotEmpty(edited.Validate());
        Assert.Empty(edited.Validate(correctionEnabled: false));
        Assert.NotEmpty((edited with { Endpoint = "http://x" }).Validate(correctionEnabled: false));

        SettingsStore.SaveCorrectionEnabled(false, _path);
        edited.Save(new PrefixProtector(), _path);

        Assert.DoesNotContain("Endpoint", File.ReadAllText(_path));
        var loaded = SettingsStore.Load(_path);
        Assert.False(loaded.Correction.Enabled);
        Assert.Empty(EditableSettings.MissingForDictation(loaded));
    }

    [Theory]
    [InlineData("Logic Apps\nDataverse\n\n dataverse ", new[] { "Logic Apps", "Dataverse" })]
    [InlineData("Azure, Entra ID; Power Platform", new[] { "Azure", "Entra ID", "Power Platform" })]
    public void Terms_are_split_trimmed_and_deduplicated(string text, string[] expected) =>
        Assert.Equal(expected, EditableSettings.ParseTerms(text));

    [Fact]
    public void Hotkey_text_round_trips()
    {
        Assert.Equal(["Ctrl", "Alt"], EditableSettings.ParseHotkey(" Ctrl +Alt "));
        Assert.Equal("Ctrl + Alt", EditableSettings.FormatHotkey(["Ctrl", "Alt"]));
    }

    [Fact]
    public void Terms_are_appended_to_correction_prompt()
    {
        Assert.Equal("P", DefaultPrompts.WithTerms("P", [" ", ""]));

        var prompt = DefaultPrompts.WithTerms("P\n", ["Dataverse", " Entra ID "]);
        Assert.StartsWith("P\n\nOdborné termíny uživatele: Dataverse, Entra ID.", prompt);
    }
}
