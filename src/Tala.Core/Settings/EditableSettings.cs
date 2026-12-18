using System.Text.Json.Nodes;
using Tala.Core.Abstractions;
using Tala.Core.Input;

namespace Tala.Core.Settings;

/// <summary>
/// The part of the settings that can be edited in the app window. Other values live only in settings.json.
/// One Foundry (AIServices) key serves both Azure Speech and Azure OpenAI.
/// </summary>
/// <param name="ApiKey">null = keep the stored key.</param>
/// <param name="Terms">Domain terms: the Azure Speech phrase list, also sent to correction.</param>
public sealed record EditableSettings(
    string Endpoint,
    string? ApiKey,
    string SpeechRegion,
    IReadOnlyList<string> Terms,
    IReadOnlyList<string> HotkeyKeys,
    bool SuppressHotkey)
{
    public static EditableSettings From(TalaSettings s) => new(
        s.AzureOpenAi.Endpoint,
        null,
        s.AzureSpeech.Region,
        s.AzureSpeech.PhraseList,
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
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!IsValidEndpoint(Endpoint))
            problems.Add("The endpoint must be an https://… address, e.g. https://my-foundry.openai.azure.com.");
        if (!IsValidRegion(SpeechRegion))
            problems.Add("The region must be an Azure region name, e.g. swedencentral.");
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

            openAi[nameof(AzureOpenAiSettings.Endpoint)] = Endpoint.Trim().TrimEnd('/');
            speech[nameof(AzureSpeechSettings.Region)] = SpeechRegion.Trim();
            speech[nameof(AzureSpeechSettings.PhraseList)] = new JsonArray(Terms.Select(t => (JsonNode?)t).ToArray());
            hotkey[nameof(HotkeySettings.Keys)] = new JsonArray(HotkeyKeys.Select(k => (JsonNode?)k).ToArray());
            hotkey[nameof(HotkeySettings.Suppress)] = SuppressHotkey;

            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                var encrypted = SettingsStore.ProtectedPrefix + protector.Protect(ApiKey.Trim());
                openAi[nameof(AzureOpenAiSettings.ApiKey)] = encrypted;
                speech[nameof(AzureSpeechSettings.Key)] = encrypted;
            }
        }, path);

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

    public static bool IsValidEndpoint(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
