using System.Diagnostics;
using System.Globalization;
using System.Text;
using Tala.Core.Providers;
using Tala.Core.Settings;
using Tala.Core.Stats;

// Porovnání korekčních modelů na surových přepisech uložených ve stats.db (vyžaduje Stats.StoreText = true).
// Endpoint, klíč a systémový prompt se berou z %AppData%\Tala\settings.json, stejně jako v aplikaci.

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
    // Stejný vstup jako v aplikaci: lexikální podoba, u starších záznamů bez ní Display.
    .Select(s => (s.Id, Text: (s.LexicalText ?? s.RawText)!, Original: s.FinalText))
    .ToList();

if (texts.Count == 0)
{
    Console.WriteLine("Ve stats.db nejsou žádné uložené přepisy. Zapni Stats.StoreText a nadiktuj pár vět.");
    return 1;
}

using var client = new AzureOpenAiClient(settings.AzureOpenAi);

// Zahřátí spojení, ať první měření nezahrnuje TLS handshake.
await new AzureOpenAiCorrector(client, Corrector(options.Models[0])).CorrectAsync("test", default);

var report = new StringBuilder();
report.AppendLine($"# Porovnání korekce ({DateTime.Now:yyyy-MM-dd HH:mm})");
report.AppendLine();
report.AppendLine($"Textů: {texts.Count}, běhů na text a model: {options.Runs}");
report.AppendLine();

var latencies = options.Models.ToDictionary(m => m.Label, _ => new List<long>());

foreach (var (id, text, original) in texts)
{
    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
    Console.WriteLine($"#{id} ({words} slov)");
    report.AppendLine($"## #{id} ({words} slov)");
    report.AppendLine();
    report.AppendLine($"- **Přepis:** {text}");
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
        Console.WriteLine($"  {model.Label,-24} median {Median(times),5} ms  min {times.Min(),5}  max {times.Max(),5}  různých výstupů {distinct}/{outputs.Count}");
        report.AppendLine($"- **{model.Label}** (median {Median(times)} ms, různých výstupů {distinct}/{outputs.Count}): {outputs[0]}");
    }
    report.AppendLine();
}

Console.WriteLine();
Console.WriteLine("Celkem");
report.AppendLine("## Celkem");
report.AppendLine();
report.AppendLine("| Model | Median | Min | Max | Měření |");
report.AppendLine("|---|---|---|---|---|");
foreach (var (label, times) in latencies.Where(kv => kv.Value.Count > 0))
{
    Console.WriteLine($"  {label,-24} median {Median(times),5} ms  min {times.Min(),5}  max {times.Max(),5}  ({times.Count} měření)");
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

    /// <summary>"gpt-6-luna:none" nebo "gpt-4o-mini" (bez reasoning_effort).</summary>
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
        Použití: dotnet run --project tools/Tala.Bench -- [volby]

          --models a:effort,b   Deploymenty k porovnání, volitelně s reasoning_effort.
                                Výchozí: gpt-6-luna:none,gpt-4o-mini
          --runs N              Běhů na text a model (výchozí 3).
          --last N              Kolik posledních session ze stats.db vzít (výchozí 10).
          --db cesta            Jiná databáze než %AppData%\Tala\stats.db.
          --out soubor.md       Uloží report s výstupy modelů v Markdownu.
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
