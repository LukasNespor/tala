using Tala.Core.Abstractions;
using System.Text.Json.Nodes;
using Tala.Core.Settings;
using Xunit;

namespace Tala.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tala-settings-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Overlay_position_is_saved_without_touching_other_settings()
    {
        File.WriteAllText(_path,
            """
            {
              // comment
              "Hotkey": { "Keys": ["Ctrl", "Alt"] },
              "AzureSpeech": { "Key": "tajne" },
            }
            """);

        SettingsStore.SaveOverlayPosition(-1200, 840, _path);

        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        Assert.Equal(-1200, (int)root["Overlay"]!["X"]!);
        Assert.Equal(840, (int)root["Overlay"]!["Y"]!);
        Assert.Equal("tajne", (string)root["AzureSpeech"]!["Key"]!);

        // Default values (e.g. the correction prompt) are not written to the file, otherwise they would get baked in.
        Assert.False(root.ContainsKey("Correction"));

        var loaded = SettingsStore.Load(_path);
        Assert.Equal(-1200, loaded.Overlay.X);
        Assert.Equal(840, loaded.Overlay.Y);
        Assert.Equal(["Ctrl", "Alt"], loaded.Hotkey.Keys);
    }

    [Fact]
    public void Reset_removes_overlay_position()
    {
        SettingsStore.SaveOverlayPosition(100, 200, _path);
        SettingsStore.SaveOverlayPosition(null, null, _path);

        var loaded = SettingsStore.Load(_path);
        Assert.Null(loaded.Overlay.X);
        Assert.Null(loaded.Overlay.Y);
    }

    [Fact]
    public void Store_text_toggle_keeps_other_stats_values()
    {
        File.WriteAllText(_path, """{ "Stats": { "StoreText": false, "TypingWpm": 55 } }""");

        SettingsStore.SaveStoreText(true, _path);

        var loaded = SettingsStore.Load(_path);
        Assert.True(loaded.Stats.StoreText);
        Assert.Equal(55, loaded.Stats.TypingWpm);
    }

    [Fact]
    public void Window_bounds_round_trip()
    {
        SettingsStore.SaveWindowBounds(new WindowSettings(10, 20, 900, 600, Maximized: true), _path);
        Assert.Equal(new WindowSettings(10, 20, 900, 600, true), SettingsStore.Load(_path).Window);

        SettingsStore.SaveWindowBounds(null, _path);
        Assert.Null(SettingsStore.Load(_path).Window);
    }

    [Fact]
    public void Missing_file_gets_no_default_values()
    {
        File.Delete(_path);

        var loaded = SettingsStore.Load(_path);
        Assert.Equal("gpt-6-luna", loaded.Correction.Deployment);
        Assert.Equal("{}", File.ReadAllText(_path).Replace("\n", "").Trim());

        SettingsStore.SaveStoreText(true, _path);
        var json = File.ReadAllText(_path);
        Assert.Contains("StoreText", json);
        Assert.DoesNotContain("Correction", json);
    }

    private sealed class ReverseProtector : ISecretProtector
    {
        public string Scheme => "dpapi";
        public string Protect(string plainText) => new(plainText.Reverse().ToArray());
        public string Unprotect(string protectedText) => new(protectedText.Reverse().ToArray());
    }

    [Fact]
    public void Plain_keys_are_encrypted_in_file_and_readable_in_memory()
    {
        File.WriteAllText(_path, """{ "AzureSpeech": { "Key": "abc", "Region": "swedencentral" }, "AzureOpenAi": { "ApiKey": "xyz" } }""");

        var settings = SettingsStore.Load(_path);
        SettingsStore.UnprotectSecrets(settings, new ReverseProtector(), _path);

        Assert.Equal("abc", settings.AzureSpeech.Key);
        Assert.Equal("xyz", settings.AzureOpenAi.ApiKey);

        var json = File.ReadAllText(_path);
        Assert.Contains("\"dpapi:cba\"", json);
        Assert.Contains("\"dpapi:zyx\"", json);
        Assert.Contains("swedencentral", json);

        // The second load decrypts and no longer changes the file.
        var again = SettingsStore.Load(_path);
        SettingsStore.UnprotectSecrets(again, new ReverseProtector(), _path);
        Assert.Equal("abc", again.AzureSpeech.Key);
        Assert.Equal(json, File.ReadAllText(_path));
    }

    [Fact]
    public void Key_encrypted_with_another_scheme_is_rejected_and_file_is_kept()
    {
        var original = """{ "AzureSpeech": { "Key": "libsecret:tala-key" }, "AzureOpenAi": { "ApiKey": "libsecret:tala-key" } }""";
        File.WriteAllText(_path, original);

        var settings = SettingsStore.Load(_path);
        var ex = Assert.Throws<InvalidOperationException>(() => SettingsStore.UnprotectSecrets(settings, new ReverseProtector(), _path));

        Assert.Contains("libsecret", ex.Message);
        Assert.Equal(original, File.ReadAllText(_path));
    }
}
