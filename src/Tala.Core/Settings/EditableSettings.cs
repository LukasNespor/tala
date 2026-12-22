using System.Text.Json.Nodes;
using Tala.Core.Abstractions;
using Tala.Core.Input;

namespace Tala.Core.Settings;

/// <summary>
/// The part of the settings that can be edited in the app window. Other values live only in settings.json.
/// One Foundry (AIServices) key serves both Azure Speech and Azure OpenAI.
/// </summary>
/// <param name="ApiKey">null = keep the stored key.</param>
/// <param name="SpeechLanguage">Azure Speech recognition locale, e.g. cs-CZ.</param>
/// <param name="SpeechModel">Recognition model.</param>
/// <param name="Terms">Domain terms: the Azure Speech phrase list, also sent to correction.</param>
/// <param name="StandardPrompt">Correction prompt for the Standard model; empty or equal to the default = the default.</param>
/// <param name="MaiPrompt">Correction prompt for MAI-Transcribe; empty or equal to the default = the default.</param>
public sealed record EditableSettings(
    string Endpoint,
    string? ApiKey,
    string SpeechRegion,
    string SpeechLanguage,
    SpeechModel SpeechModel,
    IReadOnlyList<string> Terms,
    string StandardPrompt,
    string MaiPrompt,
    IReadOnlyList<string> HotkeyKeys,
    bool SuppressHotkey)
{
    public static EditableSettings From(TalaSettings s) => new(
        s.AzureOpenAi.Endpoint,
        null,
        s.AzureSpeech.Region,
        s.AzureSpeech.Language,
        s.AzureSpeech.Model,
        s.AzureSpeech.PhraseList,
        s.Correction.SystemPrompt,
        s.Correction.MaiTranscribeSystemPrompt,
        s.Hotkey.Keys,
        s.Hotkey.Suppress);

    /// <summary>Splits text into terms by lines or commas, without empty entries and duplicates.</summary>
    public static IReadOnlyList<string> ParseTerms(string text) =>
        text.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Splits a hotkey written as "Ctrl + Alt".</summary>
    public static IReadOnlyList<string> ParseHotkey(string text) =>
        text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string FormatHotkey(IEnumerable<string> keys) => string.Join(" + ", keys);

    /// <summary>Problems with the entered values (empty list = can be saved).</summary>
    /// <param name="correctionEnabled">false = the endpoint is not used, so it may be empty.</param>
    public IReadOnlyList<string> Validate(bool correctionEnabled = true)
    {
        var problems = new List<string>();
        if ((correctionEnabled || !string.IsNullOrWhiteSpace(Endpoint)) && !IsValidEndpoint(Endpoint))
            problems.Add("The Azure OpenAI endpoint must be an https://… address, e.g. https://my-foundry.openai.azure.com.");
        if (!IsValidRegion(SpeechRegion))
            problems.Add("The region must be an Azure region name, e.g. swedencentral.");
        if (!IsValidLanguage(SpeechLanguage))
            problems.Add("The language must be a locale, e.g. cs-CZ or en-US.");
        try
        {
            HotkeyChord.Parse(HotkeyKeys);
        }
        catch (FormatException ex)
        {
            problems.Add($"Hotkey: {ex.Message}");
        }
        return problems;
    }

    /// <summary>Writes the values to settings.json and leaves the rest of the file. The key is stored encrypted.</summary>
    public void Save(ISecretProtector protector, string? path = null) =>
        SettingsStore.Patch(root =>
        {
            var openAi = SettingsStore.Section(root, nameof(TalaSettings.AzureOpenAi));
            var speech = SettingsStore.Section(root, nameof(TalaSettings.AzureSpeech));
            var hotkey = SettingsStore.Section(root, nameof(TalaSettings.Hotkey));
            var correction = SettingsStore.Section(root, nameof(TalaSettings.Correction));

            // Without correction the endpoint may be empty; an empty value is not stored.
            var endpoint = Endpoint.Trim().TrimEnd('/');
            if (endpoint.Length == 0)
                openAi.Remove(nameof(AzureOpenAiSettings.Endpoint));
            else
                openAi[nameof(AzureOpenAiSettings.Endpoint)] = endpoint;
            speech[nameof(AzureSpeechSettings.Region)] = SpeechRegion.Trim();
            speech[nameof(AzureSpeechSettings.Language)] = SpeechLanguage.Trim();
            // Only a non-default model is stored, like the prompt.
            if (SpeechModel == SpeechModel.Standard)
                speech.Remove(nameof(AzureSpeechSettings.Model));
            else
                speech[nameof(AzureSpeechSettings.Model)] = SpeechModel.ToString();
            speech[nameof(AzureSpeechSettings.PhraseList)] = new JsonArray(Terms.Select(t => (JsonNode?)t).ToArray());
            hotkey[nameof(HotkeySettings.Keys)] = new JsonArray(HotkeyKeys.Select(k => (JsonNode?)k).ToArray());
            hotkey[nameof(HotkeySettings.Suppress)] = SuppressHotkey;

            SavePrompt(correction, nameof(CorrectionSettings.SystemPrompt), StandardPrompt, SpeechModel.Standard);
            SavePrompt(correction, nameof(CorrectionSettings.MaiTranscribeSystemPrompt), MaiPrompt, SpeechModel.MaiTranscribeStreaming);
            if (correction.Count == 0)
                root.Remove(nameof(TalaSettings.Correction));

            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                var encrypted = SettingsStore.ProtectValue(ApiKey.Trim(), protector);
                openAi[nameof(AzureOpenAiSettings.ApiKey)] = encrypted;
                speech[nameof(AzureSpeechSettings.Key)] = encrypted;
            }
        }, path);

    /// <summary>The default prompt is not stored, so a newer default in code takes effect.</summary>
    private static void SavePrompt(JsonObject correction, string key, string text, SpeechModel model)
    {
        var prompt = NormalizePrompt(text);
        if (prompt.Length == 0 || IsDefaultPrompt(prompt, model))
            correction.Remove(key);
        else
            correction[key] = prompt;
    }

    /// <summary>LF line endings (a TextBox gives CRLF) and no surrounding whitespace.</summary>
    public static string NormalizePrompt(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>Compares after normalization: the default is a raw string literal whose line endings follow the checkout.</summary>
    public static bool IsDefaultPrompt(string text, SpeechModel model) =>
        NormalizePrompt(text) == NormalizePrompt(DefaultPrompts.DefaultFor(model));

    /// <summary>What is missing for dictation to work (empty list = settings are complete).</summary>
    public static IReadOnlyList<string> MissingForDictation(TalaSettings s)
    {
        var problems = new List<string>();
        var needsOpenAi = s.Correction.Enabled;

        if (string.IsNullOrWhiteSpace(s.AzureSpeech.Key) || (needsOpenAi && string.IsNullOrWhiteSpace(s.AzureOpenAi.ApiKey)))
            problems.Add("The API key is missing.");
        if (needsOpenAi && !IsValidEndpoint(s.AzureOpenAi.Endpoint))
            problems.Add("The Azure OpenAI endpoint is missing.");
        if (string.IsNullOrWhiteSpace(s.AzureSpeech.Region))
            problems.Add("The Azure Speech region is missing.");
        return problems;
    }

    /// <summary>The region becomes part of a URL, so only lowercase letters and digits are allowed.</summary>
    public static bool IsValidRegion(string value) =>
        value.Trim() is { Length: > 0 } r && r.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    /// <summary>A locale such as cs-CZ, en-US or sr-Latn-RS: a language code and at least one subtag.</summary>
    public static bool IsValidLanguage(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), "^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})+$");

    public static bool IsValidEndpoint(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
