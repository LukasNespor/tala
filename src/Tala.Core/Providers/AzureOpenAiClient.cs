using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tala.Core.Abstractions;
using Tala.Core.Settings;

namespace Tala.Core.Providers;

/// <summary>
/// Thin Azure OpenAI client. Deliberately uses HttpClient, not the SDK, so it is clear exactly
/// what is sent and nothing depends on the SDK version. Chat goes through the v1 API (/openai/v1/chat/completions).
/// </summary>
public sealed class AzureOpenAiClient : IDisposable
{
    private readonly HttpClient _http;

    public AzureOpenAiClient(AzureOpenAiSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Endpoint))
            throw new InvalidOperationException("AzureOpenAi.Endpoint is missing in settings.json.");

        _http = new HttpClient
        {
            BaseAddress = new Uri(settings.Endpoint.TrimEnd('/') + "/openai/"),
            Timeout = TimeSpan.FromSeconds(60),
        };
        _http.DefaultRequestHeaders.Add("api-key", settings.ApiKey);
    }

    public async Task<Correction> ChatAsync(string deployment, string system, string user, string? reasoningEffort, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = deployment,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user },
            },
        };
        if (!string.IsNullOrWhiteSpace(reasoningEffort))
            payload["reasoning_effort"] = reasoningEffort;

        using var resp = await _http.PostAsJsonAsync("v1/chat/completions", payload, ct);
        var body = await EnsureSuccessAsync(resp, ct);
        var json = JsonNode.Parse(body);
        return new Correction(
            json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "",
            json?["usage"]?["prompt_tokens"]?.GetValue<int>(),
            json?["usage"]?["completion_tokens"]?.GetValue<int>());
    }

    private static async Task<string> EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (resp.IsSuccessStatusCode)
            return body;

        string? message = null;
        try { message = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>(); }
        catch (JsonException) { }

        throw new HttpRequestException($"Azure OpenAI {(int)resp.StatusCode}: {message ?? body}");
    }

    public void Dispose() => _http.Dispose();
}

/// <param name="terms">The user's domain terms, appended to the prompt (see <see cref="DefaultPrompts.WithTerms"/>).</param>
/// <param name="systemPrompt">The prompt for the recognition model in use; null = <see cref="CorrectionSettings.SystemPrompt"/>.</param>
public sealed class AzureOpenAiCorrector(
    AzureOpenAiClient client, CorrectionSettings settings, IEnumerable<string>? terms = null, string? systemPrompt = null) : ITextCorrector
{
    private readonly string _systemPrompt = DefaultPrompts.WithTerms(systemPrompt ?? settings.SystemPrompt, terms ?? []);

    public string Name => settings.Deployment;

    public Task<Correction> CorrectAsync(string transcript, CancellationToken ct) =>
        client.ChatAsync(
            settings.Deployment,
            _systemPrompt,
            $"<transcript>\n{transcript}\n</transcript>",
            settings.ReasoningEffort,
            ct);
}
