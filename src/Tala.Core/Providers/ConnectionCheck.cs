using Tala.Core.Settings;

namespace Tala.Core.Providers;

/// <summary>Ověření klíče a endpointu z okna nastavení, ještě před uložením.</summary>
public static class ConnectionCheck
{
    /// <summary>Vydání tokenu Azure Speech: ověří klíč a region, nic nepřepisuje.</summary>
    public static async Task VerifySpeechAsync(string region, string key, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://{region.Trim()}.api.cognitive.microsoft.com/sts/v1.0/issueToken");
        request.Headers.Add("Ocp-Apim-Subscription-Key", key);
        request.Content = new StringContent("");

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Azure Speech {(int)response.StatusCode} {response.ReasonPhrase}");
    }

    /// <summary>Krátká korekce přes nastavený deployment: ověří endpoint, klíč i název deploymentu.</summary>
    public static async Task VerifyOpenAiAsync(string endpoint, string key, CorrectionSettings correction, CancellationToken ct)
    {
        using var client = new AzureOpenAiClient(new AzureOpenAiSettings { Endpoint = endpoint.Trim(), ApiKey = key });
        await new AzureOpenAiCorrector(client, correction).CorrectAsync("zkouška spojení", ct);
    }
}
