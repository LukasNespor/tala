using System.Windows;
using System.Windows.Controls;
using H.NotifyIcon;
using Tala.App.Audio;
using Tala.App.Interop;
using Tala.App.Overlay;
using Tala.App.Theme;
using Tala.Core.Abstractions;
using Tala.Core.Input;
using Tala.Core.Model;
using Tala.Core.Pipeline;
using Tala.Core.Providers;
using Tala.Core.Settings;
using Tala.Core.Stats;

namespace Tala.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private TalaSettings _settings = null!;
    private NAudioCapture? _audio;
    private AzureOpenAiClient? _openAi;
    private DictationPipeline? _pipeline;
    private IHotkeySource? _hook;
    private OverlayWindow? _overlay;
    private TaskbarIcon? _tray;
    private SqliteStatsRepository? _stats;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, @"Local\Tala.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        ThemeManager.Initialize(this);

        DispatcherUnhandledException += (_, args) =>
        {
            _overlay?.SetState(DictationState.Error, args.Exception.Message);
            args.Handled = true;
        };

        try
        {
            _settings = SettingsStore.Load();
            _stats = new SqliteStatsRepository(SettingsStore.DatabasePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"{ex.Message}\n\nSettings: {SettingsStore.SettingsPath}",
                "Tala could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        // Incomplete or invalid settings do not stop the app: the settings window opens so they can be completed.
        var problems = PrepareDictation();

        _overlay = new OverlayWindow(_settings.Overlay.X, _settings.Overlay.Y, SaveOverlayPosition);
        _overlay.Show();

        CreateTray();

        if (problems.Count > 0)
        {
            _overlay.SetState(DictationState.Error, "Complete the settings");
            ShowMainWindow();
            _mainWindow?.ShowProblems(problems);
        }
    }

    /// <summary>
    /// Decrypts the keys in <see cref="_settings"/> and builds the pipeline and the hotkey.
    /// Returns why dictation cannot work (empty = it can).
    /// </summary>
    private List<string> PrepareDictation()
    {
        var problems = new List<string>();
        try
        {
            SettingsStore.UnprotectSecrets(_settings, new DpapiSecretProtector());
        }
        catch (InvalidOperationException ex)
        {
            _settings.AzureSpeech.Key = "";
            _settings.AzureOpenAi.ApiKey = "";
            problems.Add(ex.Message);
        }

        problems.AddRange(EditableSettings.MissingForDictation(_settings).Where(p => !problems.Contains(p)));
        if (problems.Count == 0)
        {
            try
            {
                BuildPipeline();
            }
            catch (Exception ex)
            {
                TearDownPipeline();
                problems.Add(ex.Message);
            }
        }
        return problems;
    }

    /// <summary>
    /// Applies saved settings without a restart: reloads settings.json and rebuilds the pipeline and the hotkey.
    /// Refused while a dictation is in progress, so it is not cut off.
    /// </summary>
    private SettingsApplyResult ApplySettings()
    {
        if (_pipeline is { State: not DictationState.Idle })
            return new(false, ["A dictation is in progress. Save again when it finishes."]);

        TalaSettings settings;
        try
        {
            settings = SettingsStore.Load();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new(false, [ex.Message]);
        }

        TearDownPipeline();
        _settings = settings;
        var problems = PrepareDictation();
        _mainWindow?.UseSettings(_settings);
        if (problems.Count == 0)
            _overlay?.SetState(DictationState.Idle, null);
        else
            _overlay?.SetState(DictationState.Error, "Complete the settings");
        return new(true, problems);
    }

    /// <summary>
    /// Saves the value and rebuilds the pipeline. Refused while a dictation is in progress, before the file is
    /// written, so the file and the running app do not differ. Used by the tray menu and the Settings page.
    /// </summary>
    private SettingsApplyResult SetCorrectionEnabled(bool enabled)
    {
        if (_pipeline is { State: not DictationState.Idle })
            return new(false, ["A dictation is in progress. Try again when it finishes."]);

        try
        {
            SettingsStore.SaveCorrectionEnabled(enabled);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new(false, [$"Could not save: {ex.Message}"]);
        }

        return ApplySettings();
    }

    private void OnTrayCorrectionClick(bool enabled)
    {
        var result = SetCorrectionEnabled(enabled);
        if (!result.Applied)
        {
            // Not shown on the overlay: it would replace the state of a running dictation.
            _tray?.ShowNotification("Tala", string.Join(" ", result.Problems));
            return;
        }

        // Turning correction on may need an endpoint that was never entered.
        if (result.Problems.Count > 0)
            ShowMainWindow();
        _mainWindow?.ShowProblems(result.Problems);
    }

    private void TearDownPipeline()
    {
        _hook?.Dispose();
        _hook = null;
        _pipeline?.Dispose();
        _pipeline = null;
        _audio?.Dispose();
        _audio = null;
        _openAi?.Dispose();
        _openAi = null;
    }

    private void BuildPipeline()
    {
        _audio = new NAudioCapture();

        if (_settings.Correction.Enabled)
            _openAi = new AzureOpenAiClient(_settings.AzureOpenAi);

        ISpeechToText stt = new AzureSpeechToText(_settings.AzureSpeech);

        ITextCorrector? corrector = _settings.Correction.Enabled
            ? new AzureOpenAiCorrector(_openAi!, _settings.Correction, _settings.AzureSpeech.PhraseList,
                _settings.Correction.PromptFor(_settings.AzureSpeech.Model))
            : null;

        var injector = new ClipboardTextInjector(Dispatcher, _settings.Injection.KeepTextInClipboard, _settings.Injection.ClipboardRestoreDelayMs);

        _pipeline = new DictationPipeline(_audio, stt, corrector, injector, _stats!, _settings);

        // The pipeline raises events from worker threads; the UI is updated through the dispatcher.
        _pipeline.StateChanged += (_, args) =>
            Dispatcher.InvokeAsync(() => _overlay?.SetState(args.State, args.Detail));

        _pipeline.SessionCompleted += (_, _) =>
            Dispatcher.InvokeAsync(async () =>
            {
                if (_mainWindow is { IsVisible: true })
                    await _mainWindow.RefreshAsync();
            });

        _audio.DataAvailable += (_, args) =>
        {
            var peak = args.Peak;
            Dispatcher.InvokeAsync(() => _overlay?.SetLevel(peak));
        };

        // The hook callback only queues work on the dispatcher and returns immediately (LowLevelHooksTimeout limit).
        // Both events go through the same queue, so a short tap cannot process the release before the press.
        var pipeline = _pipeline;
        _hook = new LowLevelKeyboardHook(HotkeyChord.Parse(_settings.Hotkey.Keys), _settings.Hotkey.Suppress);
        _hook.Pressed += (_, _) => Dispatcher.InvokeAsync(pipeline.BeginRecording);
        _hook.Released += (_, _) => Dispatcher.InvokeAsync(() => Task.Run(pipeline.EndRecordingAsync));
    }

    private void CreateTray()
    {
        var menu = new ContextMenu();
        var open = CreateMenuItem("Open Tala", ShowMainWindow);
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        var correction = new MenuItem { Header = "AI correction", IsCheckable = true, IsChecked = _settings.Correction.Enabled };
        correction.Click += (_, _) => OnTrayCorrectionClick(correction.IsChecked);
        // The click already flipped the check mark; on opening it shows what is really in use.
        menu.Opened += (_, _) => correction.IsChecked = _settings.Correction.Enabled;
        menu.Items.Add(correction);
        menu.Items.Add(CreateMenuItem("Reset overlay position", () => _overlay?.ResetPosition()));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Exit", Shutdown));

        _tray = new TaskbarIcon
        {
            ToolTipText = "Tala, dictation",
            ContextMenu = menu,
            Icon = LoadTrayIcon(),
        };
        _tray.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
        _tray.ForceCreate();
    }

    public static readonly Uri IconUri = new("pack://application:,,,/Assets/tala.ico");

    /// <summary>Small icon size for the DPI, so Windows does not scale the icon and blur it.</summary>
    private static System.Drawing.Icon LoadTrayIcon()
    {
        var size = Math.Max(16, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON));
        using var stream = GetResourceStream(IconUri)!.Stream;
        return new System.Drawing.Icon(stream, size, size);
    }

    private void SaveOverlayPosition(int? x, int? y)
    {
        try
        {
            SettingsStore.SaveOverlayPosition(x, y);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // The position is only a convenience; dictation must not fail because of it.
            _overlay?.SetState(DictationState.Error, $"Could not save the position: {ex.Message}");
        }
    }

    private void ShowMainWindow()
    {
        if (_stats is null) return;

        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(_stats, _settings, () => _overlay?.ResetPosition(), ApplySettings, SetCorrectionEnabled);
            _mainWindow.Closed += (_, _) => _mainWindow = null;
            _mainWindow.Show();
        }
        else
        {
            _mainWindow.ShowFromTray();
        }
    }

    private static MenuItem CreateMenuItem(string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        return item;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.Shutdown();
        TearDownPipeline();
        _tray?.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }
}
