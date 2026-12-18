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

/// <summary>One dictation in the overview and history.</summary>
public sealed record DictationItem(long Id, string Header, string Text, string? Raw)
{
    public Visibility RawVisibility => Raw is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// Main window: overview, history of dictations with text, latency diagnostics and settings.
/// Mirrors the UI of the original Python version (Home, History, Settings).
/// </summary>
public partial class MainWindow : Window
{
    private const int RecentCount = 5;
    private const int HistoryLimit = 500;
    private const int DiagnosticsLimit = 200;

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    private readonly IStatsRepository _repo;
    private readonly TalaSettings _settings;
    private readonly Action _resetOverlay;
    private readonly Action _restart;

    /// <param name="restart">Restarts the app after saving settings (the pipeline and hook are built only at startup).</param>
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

    /// <summary>Minimizing hides the window to the tray as in the Python version.</summary>
    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            // Application.Shutdown does not raise Closing, so the position is saved here too.
            SaveBounds();
            Hide();
        }
        else
        {
            _stateBeforeMinimize = WindowState;
        }
    }

    /// <summary>Switches to Settings and shows why dictation does not work.</summary>
    public void ShowProblems(IReadOnlyList<string> problems)
    {
        ProblemText.Text = "Dictation will not work until the settings are complete:\n" + string.Join("\n", problems.Select(p => "• " + p));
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
            ? "Find the key in the Azure portal on the Foundry resource under Keys and Endpoint. It is stored encrypted."
            : "The key is stored encrypted. Leave the field empty to keep it.";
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
        var problems = form.Validate().Where(p => !p.StartsWith("Hotkey", StringComparison.Ordinal)).ToList();
        if (string.IsNullOrEmpty(key))
            problems.Add("The API key is missing.");
        if (problems.Count > 0)
        {
            TestResult.Text = string.Join(" ", problems);
            return;
        }

        TestButton.IsEnabled = false;
        TestResult.Text = "Testing…";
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
            TestResult.Text = $"OK: {string.Join(", ", checks)}.";
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            TestResult.Text = ex is TaskCanceledException ? "No response within 30 s." : ex.Message;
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
            SaveResult.Text = $"Could not save: {ex.Message}";
            return;
        }

        SaveBounds();
        _restart();
    }

    /// <summary>Shows the window hidden in the tray or brings it to the front.</summary>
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
        AddTile("Dictations", summary.Sessions.ToString("N0", Culture));
        AddTile("Words", summary.Words.ToString("N0", Culture));
        AddTile("Dictation time", Format(summary.DictationTime));
        AddTile("Words per minute", summary.WordsPerMinute.ToString("N0", Culture));
        AddTile($"Time saved (vs. {_settings.Stats.TypingWpm} wpm)", Format(summary.EstimatedTimeSaved));
        AddTile("Latency p50", summary.LatencyP50Ms is { } p50 ? $"{p50} ms" : "–");
        AddTile("Latency p95", summary.LatencyP95Ms is { } p95 ? $"{p95} ms" : "–");
        AddTile("Errors", summary.Errors.ToString("N0", Culture));
        var pricing = _settings.Pricing;
        AddTile("Transcription cost", Money(CostEstimate.Transcription(summary, pricing), pricing.Currency),
            $"Estimate: {Format(summary.TranscribedAudio)} of audio × {pricing.TranscriptionPerAudioHour.ToString(Culture)} {pricing.Currency} per hour. "
            + "Prices are set in settings.json (Pricing).");
        AddTile("Correction cost", Money(CostEstimate.Correction(summary, pricing), pricing.Currency),
            $"Estimate: {summary.CorrectionInputTokens.ToString("N0", Culture)} input and {summary.CorrectionOutputTokens.ToString("N0", Culture)} output tokens "
            + $"× {pricing.CorrectionInputPerMillionTokens.ToString(Culture)} / {pricing.CorrectionOutputPerMillionTokens.ToString(Culture)} {pricing.Currency} per million. "
            + "For older dictations without stored tokens, this is estimated from the word count.");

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
            Time = s.StartedUtc.ToLocalTime().ToString("g", Culture),
            AudioSeconds = (s.AudioMs / 1000.0).ToString("N1", Culture),
            Words = s.WordsFinal,
            s.SttLatencyMs,
            CorrectionLatencyMs = s.CorrectionLatencyMs?.ToString(Culture) ?? "",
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
            s.StartedUtc.ToLocalTime().ToString("g", Culture),
            $"recording {Seconds(s.AudioMs)}",
            $"transcription {Seconds(s.SttLatencyMs)}",
        };
        if (s.CorrectionLatencyMs is { } corr)
            parts.Add($"correction {Seconds(corr)}");
        parts.Add($"{s.WordsFinal} words");
        if (s.Error is not null)
            parts.Add(s.Error);

        var final = s.FinalText!.Trim();
        var raw = s.RawText?.Trim();
        // Original transcript only where correction changed it.
        return new DictationItem(s.Id, string.Join("  ·  ", parts), final,
            string.IsNullOrEmpty(raw) || raw == final ? null : raw);
    }

    private void ShowEmpty(TextBlock target, bool empty)
    {
        target.Text = _settings.Stats.StoreText
            ? $"No dictations yet. Hold {string.Join(" + ", _settings.Hotkey.Keys)} and speak."
            : "Dictation texts are not stored. Turn storing on in the Settings tab.";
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
            // Another application holds the clipboard. The user can click again.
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
        // The pipeline reads the value on every dictation, so the change applies immediately.
        _settings.Stats.StoreText = value;
        try
        {
            SettingsStore.SaveStoreText(value);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"The setting could not be saved; the original value returns after a restart.\n\n{ex.Message}",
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

        // The window must be at least partly on some monitor (a monitor may have been disconnected).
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
            // The window position is only a convenience.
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

    /// <summary>Small amounts with three decimals, so they do not all show as 0.00.</summary>
    private static string Money(decimal value, string currency) =>
        value.ToString(value < 1 ? "0.000" : "N2", Culture) + " " + currency;

    private static string Seconds(int ms) => (ms / 1000.0).ToString("0.0", Culture) + " s";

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
