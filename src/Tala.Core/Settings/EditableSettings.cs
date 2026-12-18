using System.Text.Json.Nodes;
using Tala.Core.Abstractions;
using Tala.Core.Input;

namespace Tala.Core.Settings;

/// <summary>
/// Část nastavení, kterou jde upravit v okně aplikace. Ostatní hodnoty zůstávají jen v settings.json.
/// Jeden klíč z Foundry (AIServices) slouží pro Azure Speech i Azure OpenAI.
/// </summary>
/// <param name="ApiKey">null = ponechat uložený klíč.</param>
/// <param name="Terms">Odborné termíny: phrase list pro Azure Speech, dostává je i korekce.</param>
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

    /// <summary>Rozdělí text na termíny: po řádcích nebo čárkách, bez prázdných a duplicit.</summary>
    public static IReadOnlyList<string> ParseTerms(string text) =>
        text.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Rozdělí zkratku zapsanou jako "Ctrl + Alt".</summary>
    public static IReadOnlyList<string> ParseHotkey(string text) =>
        text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string FormatHotkey(IEnumerable<string> keys) => string.Join(" + ", keys);

    /// <summary>Chyby ve vyplněných hodnotách (prázdný seznam = lze uložit).</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!IsValidEndpoint(Endpoint))
            problems.Add("Endpoint musí být adresa https://…, např. https://moje-foundry.openai.azure.com.");
        if (!IsValidRegion(SpeechRegion))
            problems.Add("Region musí být název oblasti Azure, např. swedencentral.");
        try
        {
            HotkeyChord.Parse(HotkeyKeys);
        }
        catch (FormatException ex)
        {
            problems.Add($"Klávesová zkratka: {ex.Message}");
        }
        return problems;
    }

    /// <summary>Zapíše hodnoty do settings.json, zbytek souboru nechá. Klíč uloží zašifrovaný.</summary>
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

    /// <summary>Co chybí, aby šlo diktovat (prázdný seznam = nastavení je úplné).</summary>
    public static IReadOnlyList<string> MissingForDictation(TalaSettings s)
    {
        var problems = new List<string>();
        var needsOpenAi = s.Correction.Enabled;

        if (string.IsNullOrWhiteSpace(s.AzureSpeech.Key) || (needsOpenAi && string.IsNullOrWhiteSpace(s.AzureOpenAi.ApiKey)))
            problems.Add("Chybí API klíč.");
        if (needsOpenAi && !IsValidEndpoint(s.AzureOpenAi.Endpoint))
            problems.Add("Chybí endpoint Azure OpenAI.");
        if (string.IsNullOrWhiteSpace(s.AzureSpeech.Region))
            problems.Add("Chybí region Azure Speech.");
        return problems;
    }

    /// <summary>Region se skládá do adresy, proto jen malá písmena a číslice.</summary>
    public static bool IsValidRegion(string value) =>
        value.Trim() is { Length: > 0 } r && r.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    public static bool IsValidEndpoint(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
