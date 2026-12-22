using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Tala.Core.Abstractions;
using Tala.Core.Model;
using Tala.App.Interop;
using Tala.Core.Providers;
using Tala.Core.Settings;

namespace Tala.App;

/// <summary>One dictation in the overview and history.</summary>
/// <param name="Header">Short meta line: time, recording length, words.</param>
/// <param name="Details">All timings and the error, shown as the tooltip of the meta line.</param>
/// <param name="Badge">"Without correction" when correction failed, "Error" for a failed dictation, otherwise null.</param>
/// <param name="Day">Group in the history: Today, Yesterday or the date.</param>
public sealed record DictationItem(long Id, string Header, string Details, string Text, string? Raw, string? Badge, bool IsError, string Day)
{
    public Visibility RawVisibility => Raw is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BadgeVisibility => Badge is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>One row of the diagnostics table.</summary>
public sealed record DiagnosticsRow(
    string Time, string AudioSeconds, int Words, string SttLatencyMs, string CorrectionLatencyMs,
    string TotalLatencyMs, string Tokens, string Status, string Info, bool IsError)
{
    public string StatusText => Status == nameof(SessionStatus.Ok) ? "OK" : Status;
}

/// <summary>
/// Main window: navigation on the left, pages for the overview, history of dictations with text,
/// latency diagnostics and settings. Colors come from the theme tokens (Theme/Tokens.*.xaml).
/// </summary>
public partial class MainWindow : Window
{
    private const int RecentCount = 5;
    private const int HistoryLimit = 500;
    private const int DiagnosticsLimit = 200;

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    private readonly IStatsRepository _repo;
    private TalaSettings _settings;
    private readonly Action _resetOverlay;
    private readonly Func<SettingsApplyResult> _applySettings;

    private readonly Func<bool, SettingsApplyResult> _setCorrectionEnabled;

    /// <param name="applySettings">Applies the saved settings without a restart.</param>
    /// <param name="setCorrectionEnabled">Saves and applies the correction switch.</param>
    public MainWindow(IStatsRepository repo, TalaSettings settings, Action resetOverlay, Func<SettingsApplyResult> applySettings,
        Func<bool, SettingsApplyResult> setCorrectionEnabled)
    {
        _repo = repo;
        _settings = settings;
        _resetOverlay = resetOverlay;
        _applySettings = applySettings;
        _setCorrectionEnabled = setCorrectionEnabled;
        InitializeComponent();

        ApplySavedBounds(settings.Window);
        StoreText.IsChecked = settings.Stats.StoreText;
        CorrectionSwitch.IsChecked = settings.Correction.Enabled;
        HotkeyKeys.ItemsSource = settings.Hotkey.Keys;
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
        ProblemText.Inlines.Clear();
        ProblemText.Inlines.Add(new System.Windows.Documents.Run("Dictation is off. ") { FontWeight = FontWeights.SemiBold });
        ProblemText.Inlines.Add(new System.Windows.Documents.Run(string.Join(" ", problems)));
        ProblemBanner.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(problems.Count == 0);
        if (problems.Count > 0)
            NavSettings.IsChecked = true;
    }


    /// <summary>The status card under the navigation: ready, or off until the settings are complete.</summary>
    private void SetStatus(bool ready)
    {
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ready ? "Tala.SuccessBrush" : "Tala.WarningBrush");
        StatusText.Text = ready ? "Ready to dictate" : "Dictation is off";
        StatusHint.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        // Checked fires for the default item while the window is being built, before the pages exist.
        if (OverviewPage is null)
            return;

        OverviewPage.Visibility = sender == NavOverview ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = sender == NavHistory ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPage.Visibility = sender == NavDiagnostics ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == NavSettings ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnShowHistory(object sender, RoutedEventArgs e) => NavHistory.IsChecked = true;

    // Each recognition model has its own correction prompt; the box shows the one for the model selected above it.
    // Edits are kept per model until Save or Discard.
    private readonly Dictionary<SpeechModel, string> _promptDrafts = [];
    private SpeechModel _promptModel;
    private bool _loadingForm;

    private void LoadSettingsForm()
    {
        var current = EditableSettings.From(_settings);
        _loadingForm = true;
        _promptDrafts[SpeechModel.Standard] = PromptForEditing(current.StandardPrompt);
        _promptDrafts[SpeechModel.MaiTranscribeStreaming] = PromptForEditing(current.MaiPrompt);
        EndpointBox.Text = current.Endpoint;
        RegionBox.Text = current.SpeechRegion;
        LanguageBox.Text = current.SpeechLanguage;
        ModelBox.SelectedItem = ModelBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == current.SpeechModel.ToString()) ?? ModelBox.Items[0];
        _loadingForm = false;
        ShowPromptFor(SelectedModel());
        TermsBox.Text = string.Join(Environment.NewLine, current.Terms);
        HotkeyBox.Text = EditableSettings.FormatHotkey(current.HotkeyKeys);
        SuppressBox.IsChecked = current.SuppressHotkey;
        ApiKeyHint.Text = string.IsNullOrEmpty(StoredKey())
            ? "Find the key in the Azure portal on the Foundry resource under Keys and Endpoint. It is stored encrypted."
            : "The key is stored encrypted. Leave the field empty to keep it.";
    }

    /// <summary>Line breaks as the TextBox expects them, whatever the stored value uses.</summary>
    private static string PromptForEditing(string prompt) =>
        EditableSettings.NormalizePrompt(prompt).Replace("\n", Environment.NewLine);

    private void OnResetPrompt(object sender, RoutedEventArgs e) =>
        PromptBox.Text = PromptForEditing(DefaultPrompts.DefaultFor(_promptModel));

    private SpeechModel SelectedModel() =>
        ModelBox.SelectedItem is ComboBoxItem { Tag: string model } ? Enum.Parse<SpeechModel>(model) : SpeechModel.Standard;

    private void OnModelChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged fires while the window is built and while the form loads; the drafts are not ready then.
        if (_loadingForm || PromptBox is null || _promptDrafts.Count == 0)
            return;
        _promptDrafts[_promptModel] = PromptBox.Text;
        ShowPromptFor(SelectedModel());
    }

    private void ShowPromptFor(SpeechModel model)
    {
        _promptModel = model;
        PromptBox.Text = _promptDrafts[model];
        var name = model == SpeechModel.MaiTranscribeStreaming ? "MAI-Transcribe" : "Standard";
        PromptCaption.Text = $"Instructions for the model that adds punctuation and fixes the transcript, for the {name} model selected above. "
            + "Domain terms are appended automatically.";
    }

    private string StoredKey() =>
        _settings.AzureOpenAi.ApiKey is { Length: > 0 } k ? k : _settings.AzureSpeech.Key;

    private EditableSettings ReadSettingsForm()
    {
        _promptDrafts[_promptModel] = PromptBox.Text;
        return new(
            EndpointBox.Text,
            string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? null : ApiKeyBox.Password.Trim(),
            RegionBox.Text,
            LanguageBox.Text,
            SelectedModel(),
            EditableSettings.ParseTerms(TermsBox.Text),
            _promptDrafts[SpeechModel.Standard],
            _promptDrafts[SpeechModel.MaiTranscribeStreaming],
            EditableSettings.ParseHotkey(HotkeyBox.Text),
            SuppressBox.IsChecked == true);
    }

    private async void OnTestConnection(object sender, RoutedEventArgs e)
    {
        var form = ReadSettingsForm();
        var key = form.ApiKey ?? StoredKey();
        var problems = form.Validate(_settings.Correction.Enabled).Where(p => !p.StartsWith("Hotkey", StringComparison.Ordinal)).ToList();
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
                checks.Add($"correction ({_settings.Correction.Deployment})");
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
        var problems = form.Validate(_settings.Correction.Enabled);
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
        var result = _applySettings();
        if (!result.Applied)
        {
            SaveResult.Text = "Saved, not applied yet. " + string.Join(" ", result.Problems);
            return;
        }

        ShowProblems(result.Problems);
        if (result.Problems.Count > 0)
        {
            SaveResult.Text = "Saved, but dictation does not work yet.";
            return;
        }

        ApiKeyBox.Clear();
        LoadSettingsForm();
        SaveResult.Text = "Saved and applied.";
    }

    /// <summary>The settings reloaded after saving; the window shows and edits these from now on.</summary>
    public void UseSettings(TalaSettings settings)
    {
        _settings = settings;
        // Parts of the window filled from the settings only in the constructor.
        HotkeyKeys.ItemsSource = settings.Hotkey.Keys;
        StoreText.IsChecked = settings.Stats.StoreText;
        CorrectionSwitch.IsChecked = settings.Correction.Enabled;
        // Diagnostics says whether correction is off.
        if (IsLoaded)
            _ = RefreshAsync();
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

        WordsValue.Text = summary.Words.ToString("N0", Culture);
        WordsSub.Text = $"in {summary.Sessions.ToString("N0", Culture)} dictations";
        SavedValue.Text = Format(summary.EstimatedTimeSaved);
        SavedSub.Text = $"compared with typing at {_settings.Stats.TypingWpm} wpm";
        PaceValue.Text = summary.WordsPerMinute.ToString("N0", Culture);
        PaceSub.Text = $"{Format(summary.DictationTime)} of dictation";

        P50Value.Text = Latency(summary.LatencyP50Ms);
        P95Value.Text = Latency(summary.LatencyP95Ms);
        ErrorsValue.Text = summary.Errors == 0 ? "None" : summary.Errors.ToString("N0", Culture);
        ErrorsChip.Style = (Style)FindResource(summary.Errors == 0 ? "Tala.Chip.Success" : "Tala.Chip.Error");

        var pricing = _settings.Pricing;
        var transcription = CostEstimate.Transcription(summary, pricing);
        var correction = CostEstimate.Correction(summary, pricing);
        TranscriptionCost.Text = Money(transcription, pricing.Currency);
        CorrectionCost.Text = Money(correction, pricing.Currency);
        TotalCost.Text = Money(transcription + correction, pricing.Currency);
        var standardAudio = summary.TranscribedAudio - summary.MaiTranscribedAudio;
        TranscriptionCostRow.ToolTip =
            $"Estimate: Standard {Format(standardAudio)} of audio × {pricing.TranscriptionPerAudioHour.ToString(Culture)} {pricing.Currency} per hour"
            + (summary.MaiTranscribedAudio > TimeSpan.Zero
                ? $", MAI-Transcribe {Format(summary.MaiTranscribedAudio)} × {pricing.MaiTranscribePerAudioHour.ToString(Culture)} {pricing.Currency} per hour"
                : "")
            + ". Prices are set in settings.json (Pricing).";
        CorrectionCostRow.ToolTip =
            $"Estimate: {summary.CorrectionInputTokens.ToString("N0", Culture)} input and {summary.CorrectionOutputTokens.ToString("N0", Culture)} output tokens "
            + $"× {pricing.CorrectionInputPerMillionTokens.ToString(Culture)} / {pricing.CorrectionOutputPerMillionTokens.ToString(Culture)} {pricing.Currency} per million. "
            + "For older dictations without stored tokens, this is estimated from the word count.";

        var items = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FinalText))
            .Select(ToItem)
            .ToList();

        RecentList.ItemsSource = items.Take(RecentCount).ToList();
        RecentCard.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var history = new ListCollectionView(items);
        history.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DictationItem.Day)));
        HistoryList.ItemsSource = history;
        ShowEmpty(RecentEmpty, items.Count == 0);
        ShowEmpty(HistoryEmpty, items.Count == 0);

        var diagnostics = sessions.Take(DiagnosticsLimit).ToList();
        Diagnostics.ItemsSource = diagnostics.Select(s => new DiagnosticsRow(
            Time: Day(s.StartedUtc) is var day && day == "Today"
                ? s.StartedUtc.ToLocalTime().ToString("t", Culture)
                : s.StartedUtc.ToLocalTime().ToString("g", Culture),
            AudioSeconds: (s.AudioMs / 1000.0).ToString("N1", Culture),
            Words: s.WordsFinal,
            SttLatencyMs: s.SttLatencyMs.ToString("N0", Culture),
            CorrectionLatencyMs: s.CorrectionLatencyMs?.ToString("N0", Culture) ?? "–",
            TotalLatencyMs: s.TotalLatencyMs.ToString("N0", Culture),
            Tokens: s.CorrectionInputTokens is { } i ? $"{i.ToString("N0", Culture)} / {s.CorrectionOutputTokens?.ToString("N0", Culture)}" : "–",
            Status: s.Status.ToString(),
            Info: s.Error ?? $"{s.SttProvider}{(s.CorrectorModel is null ? "" : " · " + s.CorrectorModel)}",
            IsError: s.Status == SessionStatus.Error)).ToList();

        var ok = diagnostics.Where(s => s.Status == SessionStatus.Ok).ToList();
        SttMedian.Text = Latency(Percentile(ok.Select(s => s.SttLatencyMs), 0.5));
        CorrectionMedian.Text = Latency(Percentile(ok.Where(s => s.CorrectionLatencyMs is not null).Select(s => s.CorrectionLatencyMs!.Value), 0.5));
        CorrectionModel.Text = _settings.Correction.Enabled ? _settings.Correction.Deployment : "correction is off";
        TotalP95.Text = Latency(Percentile(ok.Select(s => s.TotalLatencyMs), 0.95));
        var failed = diagnostics.Count(s => s.Status == SessionStatus.Error);
        FailedValue.Text = $"{failed.ToString("N0", Culture)} of {diagnostics.Count.ToString("N0", Culture)}";
        DiagnosticsSubtitle.Text = $"Latency of each step after the key is released, in milliseconds. Last {diagnostics.Count.ToString("N0", Culture)} dictations.";
    }

    private static DictationItem ToItem(DictationSession s)
    {
        var started = s.StartedUtc.ToLocalTime();
        var header = $"{started.ToString("t", Culture)}  ·  {Seconds(s.AudioMs)}  ·  {s.WordsFinal} words";

        var details = new List<string>
        {
            started.ToString("g", Culture),
            $"recording {Seconds(s.AudioMs)}",
            $"transcription {Seconds(s.SttLatencyMs)}",
        };
        if (s.CorrectionLatencyMs is { } corr)
            details.Add($"correction {Seconds(corr)}");
        if (s.Error is not null)
            details.Add(s.Error);

        var isError = s.Status == SessionStatus.Error;
        var badge = isError ? "Error" : s.Error is not null ? "Without correction" : null;

        var final = s.FinalText!.Trim();
        var raw = s.RawText?.Trim();
        // Original transcript only where correction changed it.
        return new DictationItem(s.Id, header, string.Join("  ·  ", details), final,
            string.IsNullOrEmpty(raw) || raw == final ? null : raw, badge, isError, Day(s.StartedUtc));
    }

    private static string Day(DateTimeOffset startedUtc)
    {
        var date = startedUtc.ToLocalTime().Date;
        return date == DateTime.Today ? "Today"
            : date == DateTime.Today.AddDays(-1) ? "Yesterday"
            : date.ToString("D", Culture);
    }

    /// <summary>Nearest-rank percentile, null without values.</summary>
    private static int? Percentile(IEnumerable<int> values, double p)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
            return null;
        var rank = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Count - 1)];
    }

    private static string Latency(int? ms) => ms is { } v ? $"{v.ToString("N0", Culture)} ms" : "–";

    private void ShowEmpty(TextBlock target, bool empty)
    {
        target.Text = _settings.Stats.StoreText
            ? $"No dictations yet. Hold {string.Join(" + ", _settings.Hotkey.Keys)} and speak."
            : "Dictation texts are not stored. Turn on “Store dictation texts” in Settings.";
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

    private void OnCorrectionChanged(object sender, RoutedEventArgs e)
    {
        var result = _setCorrectionEnabled(CorrectionSwitch.IsChecked == true);
        if (!result.Applied)
        {
            CorrectionSwitch.IsChecked = _settings.Correction.Enabled;
            MessageBox.Show(this, string.Join(" ", result.Problems), "Tala", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ShowProblems(result.Problems);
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

    private int _period;

    private DateTimeOffset? PeriodStartUtc()
    {
        var today = new DateTimeOffset(DateTime.Today);
        return _period switch
        {
            0 => today,
            1 => today.AddDays(-6),
            2 => today.AddDays(-29),
            _ => null,
        };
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

    private async void OnPeriodChanged(object sender, RoutedEventArgs e)
    {
        _period = int.Parse((string)((FrameworkElement)sender).Tag, CultureInfo.InvariantCulture);
        if (IsLoaded) await RefreshAsync();
    }

    private void OnDiscardSettings(object sender, RoutedEventArgs e)
    {
        LoadSettingsForm();
        ApiKeyBox.Clear();
        SaveResult.Text = "Changes apply when you save.";
    }
}

/// <param name="Applied">false = saved to settings.json but not in use yet (a dictation was in progress or the file could not be read).</param>
/// <param name="Problems">Why dictation cannot work, or why the settings were not applied.</param>
public sealed record SettingsApplyResult(bool Applied, IReadOnlyList<string> Problems);
