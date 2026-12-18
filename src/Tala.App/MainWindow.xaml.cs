using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Tala.Core.Abstractions;
using Tala.Core.Model;
using Tala.App.Interop;
using Tala.Core.Providers;
using Tala.Core.Settings;

namespace Tala.App;

/// <summary>Jeden diktát v přehledu a historii.</summary>
public sealed record DictationItem(long Id, string Header, string Text, string? Raw)
{
    public Visibility RawVisibility => Raw is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// Hlavní okno: přehled, historie diktátů s textem, diagnostika latencí a nastavení.
/// Odpovídá UI původní Python verze (Home, History, Settings).
/// </summary>
public partial class MainWindow : Window
{
    private const int RecentCount = 5;
    private const int HistoryLimit = 500;
    private const int DiagnosticsLimit = 200;

    private static readonly CultureInfo Cs = CultureInfo.GetCultureInfo("cs-CZ");

    private readonly IStatsRepository _repo;
    private readonly TalaSettings _settings;
    private readonly Action _resetOverlay;
    private readonly Action _restart;

    /// <param name="restart">Restart aplikace po uložení nastavení (pipeline a hook se staví jen při startu).</param>
    public MainWindow(IStatsRepository repo, TalaSettings settings, Action resetOverlay, Action restart)
    {
        _repo = repo;
        _settings = settings;
        _resetOverlay = resetOverlay;
        _restart = restart;
        InitializeComponent();

        ApplySavedBounds(settings.Window);
        StoreText.IsChecked = settings.Stats.StoreText;
        LoadSettingsForm();

        Loaded += async (_, _) => await RefreshAsync();
        Closing += (_, _) => SaveBounds();
        StateChanged += OnStateChanged;
    }

    private WindowState _stateBeforeMinimize = WindowState.Normal;

    /// <summary>Minimalizace okno schová do trayi jako v Python verzi.</summary>
    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            // Application.Shutdown nevyvolá Closing, takže pozici ukládáme i tady.
            SaveBounds();
            Hide();
        }
        else
        {
            _stateBeforeMinimize = WindowState;
        }
    }

    /// <summary>Přepne na Nastavení a ukáže, proč nejde diktovat.</summary>
    public void ShowProblems(IReadOnlyList<string> problems)
    {
        ProblemText.Text = "Diktování nefunguje, dokud nastavení nedoplníš:\n" + string.Join("\n", problems.Select(p => "• " + p));
        ProblemBanner.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (problems.Count > 0)
            Tabs.SelectedItem = SettingsTab;
    }

    public void ShowSettingsTab() => Tabs.SelectedItem = SettingsTab;

    private void LoadSettingsForm()
    {
        var current = EditableSettings.From(_settings);
        EndpointBox.Text = current.Endpoint;
        RegionBox.Text = current.SpeechRegion;
        TermsBox.Text = string.Join(Environment.NewLine, current.Terms);
        HotkeyBox.Text = EditableSettings.FormatHotkey(current.HotkeyKeys);
        SuppressBox.IsChecked = current.SuppressHotkey;
        ApiKeyHint.Text = string.IsNullOrEmpty(StoredKey())
            ? "Klíč najdeš v Azure portálu u resource Foundry v části Klíče a koncový bod. Uloží se zašifrovaný."
            : "Klíč je uložený zašifrovaný. Nech pole prázdné, pokud ho nechceš měnit.";
    }

    private string StoredKey() =>
        _settings.AzureOpenAi.ApiKey is { Length: > 0 } k ? k : _settings.AzureSpeech.Key;

    private EditableSettings ReadSettingsForm() => new(
        EndpointBox.Text,
        string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? null : ApiKeyBox.Password.Trim(),
        RegionBox.Text,
        EditableSettings.ParseTerms(TermsBox.Text),
        EditableSettings.ParseHotkey(HotkeyBox.Text),
        SuppressBox.IsChecked == true);

    private async void OnTestConnection(object sender, RoutedEventArgs e)
    {
        var form = ReadSettingsForm();
        var key = form.ApiKey ?? StoredKey();
        var problems = form.Validate().Where(p => !p.StartsWith("Klávesová", StringComparison.Ordinal)).ToList();
        if (string.IsNullOrEmpty(key))
            problems.Add("Chybí API klíč.");
        if (problems.Count > 0)
        {
            TestResult.Text = string.Join(" ", problems);
            return;
        }

        TestButton.IsEnabled = false;
        TestResult.Text = "Zkouším…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var checks = new List<string>();
            await ConnectionCheck.VerifySpeechAsync(form.SpeechRegion, key, cts.Token);
            checks.Add("Speech");
            if (_settings.Correction.Enabled)
            {
                await ConnectionCheck.VerifyOpenAiAsync(form.Endpoint, key, _settings.Correction, cts.Token);
                checks.Add($"korekce ({_settings.Correction.Deployment})");
            }
            TestResult.Text = $"V pořádku: {string.Join(", ", checks)}.";
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            TestResult.Text = ex is TaskCanceledException ? "Bez odpovědi do 30 s." : ex.Message;
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        var form = ReadSettingsForm();
        var problems = form.Validate();
        if (problems.Count > 0)
        {
            SaveResult.Text = string.Join(" ", problems);
            return;
        }

        try
        {
            form.Save(new DpapiSecretProtector());
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            SaveResult.Text = $"Nepodařilo se uložit: {ex.Message}";
            return;
        }

        SaveBounds();
        _restart();
    }

    /// <summary>Zobrazí okno schované v trayi nebo ho přenese do popředí.</summary>
    public void ShowFromTray()
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = _stateBeforeMinimize;
        Activate();
    }

    public async Task RefreshAsync()
    {
        var summary = await _repo.GetSummaryAsync(PeriodStartUtc(), _settings.Stats.TypingWpm);
        var sessions = await _repo.GetRecentAsync(HistoryLimit);

        Tiles.Children.Clear();
        AddTile("Diktátů", summary.Sessions.ToString("N0", Cs));
        AddTile("Slov", summary.Words.ToString("N0", Cs));
        AddTile("Čas diktování", Format(summary.DictationTime));
        AddTile("Slov za minutu", summary.WordsPerMinute.ToString("N0", Cs));
        AddTile($"Ušetřeno (vs. {_settings.Stats.TypingWpm} sl./min)", Format(summary.EstimatedTimeSaved));
        AddTile("Latence p50", summary.LatencyP50Ms is { } p50 ? $"{p50} ms" : "–");
        AddTile("Latence p95", summary.LatencyP95Ms is { } p95 ? $"{p95} ms" : "–");
        AddTile("Chyb", summary.Errors.ToString("N0", Cs));
        var pricing = _settings.Pricing;
        AddTile("Náklady přepis", Money(CostEstimate.Transcription(summary, pricing), pricing.Currency),
            $"Odhad: {Format(summary.TranscribedAudio)} zvuku × {pricing.TranscriptionPerAudioHour.ToString(Cs)} {pricing.Currency} za hodinu. "
            + "Ceník se nastavuje v settings.json (Pricing).");
        AddTile("Náklady korekce", Money(CostEstimate.Correction(summary, pricing), pricing.Currency),
            $"Odhad: {summary.CorrectionInputTokens.ToString("N0", Cs)} vstupních a {summary.CorrectionOutputTokens.ToString("N0", Cs)} výstupních tokenů "
            + $"× {pricing.CorrectionInputPerMillionTokens.ToString(Cs)} / {pricing.CorrectionOutputPerMillionTokens.ToString(Cs)} {pricing.Currency} za milion. "
            + "U starších diktátů bez uložených tokenů jde o odhad podle počtu slov.");

        var items = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FinalText))
            .Select(ToItem)
            .ToList();

        RecentList.ItemsSource = items.Take(RecentCount).ToList();
        HistoryList.ItemsSource = items;
        ShowEmpty(RecentEmpty, items.Count == 0);
        ShowEmpty(HistoryEmpty, items.Count == 0);

        Diagnostics.ItemsSource = sessions.Take(DiagnosticsLimit).Select(s => new
        {
            Time = s.StartedUtc.ToLocalTime().ToString("d.M. HH:mm:ss", Cs),
            AudioSeconds = (s.AudioMs / 1000.0).ToString("N1", Cs),
            Words = s.WordsFinal,
            s.SttLatencyMs,
            CorrectionLatencyMs = s.CorrectionLatencyMs?.ToString(Cs) ?? "",
            s.TotalLatencyMs,
            Tokens = s.CorrectionInputTokens is { } i ? $"{i} / {s.CorrectionOutputTokens}" : "",
            Status = s.Status.ToString(),
            Info = s.Error ?? $"{s.SttProvider}{(s.CorrectorModel is null ? "" : " + " + s.CorrectorModel)}",
        }).ToList();
    }

    private static DictationItem ToItem(DictationSession s)
    {
        var parts = new List<string>
        {
            s.StartedUtc.ToLocalTime().ToString("d. M. yyyy HH:mm", Cs),
            $"nahrávka {Seconds(s.AudioMs)}",
            $"přepis {Seconds(s.SttLatencyMs)}",
        };
        if (s.CorrectionLatencyMs is { } corr)
            parts.Add($"korekce {Seconds(corr)}");
        parts.Add($"{s.WordsFinal} slov");
        if (s.Error is not null)
            parts.Add(s.Error);

        var final = s.FinalText!.Trim();
        var raw = s.RawText?.Trim();
        // Původní přepis jen tam, kde ho korekce změnila.
        return new DictationItem(s.Id, string.Join("  ·  ", parts), final,
            string.IsNullOrEmpty(raw) || raw == final ? null : raw);
    }

    private void ShowEmpty(TextBlock target, bool empty)
    {
        target.Text = _settings.Stats.StoreText
            ? $"Zatím žádné diktáty. Drž {string.Join(" + ", _settings.Hotkey.Keys)} a mluv."
            : "Texty diktátů se neukládají. Zapni ukládání v záložce Nastavení.";
        target.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DictationItem item)
            return;

        try
        {
            Clipboard.SetDataObject(item.Text, true);
        }
        catch (COMException)
        {
            // Schránku drží jiná aplikace. Uživatel může kliknout znovu.
        }
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DictationItem item)
            return;

        await _repo.ClearTextAsync(item.Id);
        await RefreshAsync();
    }

    private async void OnStoreTextChanged(object sender, RoutedEventArgs e)
    {
        var value = StoreText.IsChecked == true;
        // Pipeline čte hodnotu při každém diktátu, změna platí hned.
        _settings.Stats.StoreText = value;
        try
        {
            SettingsStore.SaveStoreText(value);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Nastavení se nepodařilo uložit, po restartu se vrátí původní hodnota.\n\n{ex.Message}",
                "Tala", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        await RefreshAsync();
    }

    private void OnResetOverlay(object sender, RoutedEventArgs e) => _resetOverlay();

    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenShell(SettingsStore.SettingsPath);

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) => OpenShell(SettingsStore.DataDirectory);

    private static void OpenShell(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private void ApplySavedBounds(WindowSettings? bounds)
    {
        if (bounds is null || bounds.Width < MinWidth || bounds.Height < MinHeight)
            return;

        // Okno musí být aspoň částečně na některém monitoru (monitor mohl být odpojen).
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var titleBar = new Rect(bounds.Left, bounds.Top, bounds.Width, 32);
        if (!screen.IntersectsWith(titleBar))
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        if (bounds.Maximized)
            WindowState = WindowState.Maximized;
    }

    private void SaveBounds()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width <= 0)
            return;
        var maximized = WindowState == WindowState.Maximized
                        || (WindowState == WindowState.Minimized && _stateBeforeMinimize == WindowState.Maximized);
        var bounds = new WindowSettings(r.Left, r.Top, r.Width, r.Height, maximized);
        _settings.Window = bounds;

        try
        {
            SettingsStore.SaveWindowBounds(bounds);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Pozice okna je jen pohodlí.
        }
    }

    private DateTimeOffset? PeriodStartUtc()
    {
        var today = new DateTimeOffset(DateTime.Today);
        return Period.SelectedIndex switch
        {
            0 => today,
            1 => today.AddDays(-6),
            2 => today.AddDays(-29),
            _ => null,
        };
    }

    private void AddTile(string caption, string value, string? tooltip = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 12), ToolTip = tooltip, Background = System.Windows.Media.Brushes.Transparent };
        panel.Children.Add(new TextBlock { Text = caption, Opacity = 0.65, FontSize = 12 });
        panel.Children.Add(new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeights.SemiBold });
        Tiles.Children.Add(panel);
    }

    /// <summary>Malé částky na tři desetinná místa, ať není všude 0,00.</summary>
    private static string Money(decimal value, string currency) =>
        value.ToString(value < 1 ? "0.000" : "N2", Cs) + " " + currency;

    private static string Seconds(int ms) => (ms / 1000.0).ToString("0.0", Cs) + " s";

    private static string Format(TimeSpan t)
    {
        var sign = t < TimeSpan.Zero ? "−" : "";
        t = t.Duration();
        return t.TotalHours >= 1
            ? $"{sign}{(int)t.TotalHours} h {t.Minutes} min"
            : $"{sign}{t.Minutes} min {t.Seconds} s";
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnPeriodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await RefreshAsync();
    }
}
