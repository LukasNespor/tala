using System.Diagnostics;
using System.Globalization;
using System.Text;
using Tala.Core.Providers;
using Tala.Core.Settings;
using Tala.Core.Stats;

// Compares correction models on raw transcripts stored in stats.db (requires Stats.StoreText = true).
// Endpoint, key and system prompt come from %AppData%\Tala\settings.json, as in the app.

var options = BenchOptions.Parse(args);
if (options is null)
{
    Console.WriteLine(BenchOptions.Usage);
    return 1;
}

var settings = SettingsStore.Load();
SettingsStore.UnprotectSecrets(settings, new Tala.App.Interop.DpapiSecretProtector());
var repo = new SqliteStatsRepository(options.DatabasePath ?? SettingsStore.DatabasePath);

var texts = (await repo.GetRecentAsync(options.Last))
    .Where(s => !string.IsNullOrWhiteSpace(s.LexicalText ?? s.RawText))
    .OrderBy(s => s.Id)
    // Same input as in the app: the lexical form, Display for older records without it.
    .Select(s => (s.Id, Text: (s.LexicalText ?? s.RawText)!, Original: s.FinalText))
    .ToList();

if (texts.Count == 0)
{
    Console.WriteLine("stats.db contains no stored transcripts. Turn on Stats.StoreText and dictate a few sentences.");
    return 1;
}

using var client = new AzureOpenAiClient(settings.AzureOpenAi);

// Warm up the connection so the first measurement does not include the TLS handshake.
await new AzureOpenAiCorrector(client, Corrector(options.Models[0])).CorrectAsync("test", default);

var report = new StringBuilder();
report.AppendLine($"# Correction comparison ({DateTime.Now:yyyy-MM-dd HH:mm})");
report.AppendLine();
report.AppendLine($"Texts: {texts.Count}, runs per text and model: {options.Runs}");
report.AppendLine();

var latencies = options.Models.ToDictionary(m => m.Label, _ => new List<long>());

foreach (var (id, text, original) in texts)
{
    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
    Console.WriteLine($"#{id} ({words} slov)");
    report.AppendLine($"## #{id} ({words} slov)");
    report.AppendLine();
    report.AppendLine($"- **Transcript:** {text}");
    if (original is not null)
        report.AppendLine($"- **Aplikace:** {original}");

    foreach (var model in options.Models)
    {
        var corrector = new AzureOpenAiCorrector(client, Corrector(model), settings.AzureSpeech.PhraseList);
        var times = new List<long>();
        var outputs = new List<string>();
        for (var i = 0; i < options.Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                outputs.Add((await corrector.CorrectAsync(text, default)).Text.Trim());
                times.Add(sw.ElapsedMilliseconds);
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"  {model.Label}: {ex.Message}");
                break;
            }
        }

        if (times.Count == 0)
        {
            report.AppendLine($"- **{model.Label}:** chyba");
            continue;
        }

        latencies[model.Label].AddRange(times);
        var distinct = outputs.Distinct().Count();
        Console.WriteLine($"  {model.Label,-24} median {Median(times),5} ms  min {times.Min(),5}  max {times.Max(),5}  distinct outputs {distinct}/{outputs.Count}");
        report.AppendLine($"- **{model.Label}** (median {Median(times)} ms, distinct outputs {distinct}/{outputs.Count}): {outputs[0]}");
    }
    report.AppendLine();
}

Console.WriteLine();
Console.WriteLine("Celkem");
report.AppendLine("## Celkem");
report.AppendLine();
report.AppendLine("| Model | Median | Min | Max | Samples |");
report.AppendLine("|---|---|---|---|---|");
foreach (var (label, times) in latencies.Where(kv => kv.Value.Count > 0))
{
    Console.WriteLine($"  {label,-24} median {Median(times),5} ms  min {times.Min(),5}  max {times.Max(),5}  ({times.Count} samples)");
    report.AppendLine($"| {label} | {Median(times)} ms | {times.Min()} ms | {times.Max()} ms | {times.Count} |");
}

if (options.OutputPath is not null)
{
    File.WriteAllText(options.OutputPath, report.ToString());
    Console.WriteLine();
    Console.WriteLine($"Report: {Path.GetFullPath(options.OutputPath)}");
}

return 0;

CorrectionSettings Corrector(ModelSpec m) => new()
{
    Deployment = m.Deployment,
    ReasoningEffort = m.ReasoningEffort,
    SystemPrompt = settings.Correction.SystemPrompt,
};

static long Median(List<long> values)
{
    var sorted = values.Order().ToList();
    return sorted[sorted.Count / 2];
}

internal sealed record ModelSpec(string Deployment, string? ReasoningEffort)
{
    public string Label => ReasoningEffort is null ? Deployment : $"{Deployment}/{ReasoningEffort}";

    /// <summary>"gpt-6-luna:none" or "gpt-4o-mini" (without reasoning_effort).</summary>
    public static ModelSpec Parse(string value)
    {
        var parts = value.Split(':', 2);
        return new ModelSpec(parts[0], parts.Length == 2 && parts[1].Length > 0 ? parts[1] : null);
    }
}

internal sealed class BenchOptions
{
    public const string Usage =
        """
        Usage: dotnet run --project tools/Tala.Bench -- [options]

          --models a:effort,b   Deployments to compare, optionally with reasoning_effort.
                                Default: gpt-6-luna:none,gpt-4o-mini
          --runs N              Runs per text and model (default 3).
          --last N              How many recent sessions to take from stats.db (default 10).
          --db path             A database other than %AppData%\Tala\stats.db.
          --out file.md         Saves a Markdown report with the model outputs.
        """;

    public List<ModelSpec> Models { get; private set; } = [ModelSpec.Parse("gpt-6-luna:none"), ModelSpec.Parse("gpt-4o-mini")];
    public int Runs { get; private set; } = 3;
    public int Last { get; private set; } = 10;
    public string? DatabasePath { get; private set; }
    public string? OutputPath { get; private set; }

    public static BenchOptions? Parse(string[] args)
    {
        var o = new BenchOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--models" when value is not null:
                    o.Models = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ModelSpec.Parse).ToList();
                    i++;
                    break;
                case "--runs" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var runs) && runs > 0:
                    o.Runs = runs;
                    i++;
                    break;
                case "--last" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var last) && last > 0:
                    o.Last = last;
                    i++;
                    break;
                case "--db" when value is not null:
                    o.DatabasePath = value;
                    i++;
                    break;
                case "--out" when value is not null:
                    o.OutputPath = value;
                    i++;
                    break;
                default:
                    return null;
            }
        }
        return o.Models.Count > 0 ? o : null;
    }
}
