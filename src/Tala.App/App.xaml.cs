using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using H.NotifyIcon;
using Tala.App.Audio;
using Tala.App.Interop;
using Tala.App.Overlay;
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
    private LowLevelKeyboardHook? _hook;
    private OverlayWindow? _overlay;
    private TaskbarIcon? _tray;
    private SqliteStatsRepository? _stats;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, @"Local\Tala.SingleInstance", out var isFirst);
        if (!isFirst && e.Args.Contains(RestartArg))
        {
            // Restart po uložení nastavení: počkáme, až původní instance skončí.
            try { isFirst = _singleInstance.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { isFirst = true; }
        }
        if (!isFirst)
        {
            Shutdown();
            return;
        }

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
                $"{ex.Message}\n\nNastavení: {SettingsStore.SettingsPath}",
                "Tala se nepodařilo spustit", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        // Neúplné nebo chybné nastavení aplikaci neukončí: otevře se okno s nastavením, kde jde doplnit.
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
                problems.Add(ex.Message);
            }
        }

        _overlay = new OverlayWindow(_settings.Overlay.X, _settings.Overlay.Y, SaveOverlayPosition);
        _overlay.Show();

        CreateTray();

        if (problems.Count > 0)
        {
            _overlay.SetState(DictationState.Error, "Doplň nastavení");
            ShowMainWindow();
            _mainWindow?.ShowProblems(problems);
        }
        else if (e.Args.Contains(RestartArg))
        {
            ShowMainWindow();
            _mainWindow?.ShowSettingsTab();
        }
    }

    private const string RestartArg = "--restart";

    /// <summary>Spustí novou instanci a tuto ukončí. Nová počká na uvolnění mutexu v OnExit.</summary>
    private void Restart()
    {
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, RestartArg) { UseShellExecute = false });
        Shutdown();
    }

    private void BuildPipeline()
    {
        _audio = new NAudioCapture();

        if (_settings.Correction.Enabled)
            _openAi = new AzureOpenAiClient(_settings.AzureOpenAi);

        ISpeechToText stt = new AzureSpeechToText(_settings.AzureSpeech);

        ITextCorrector? corrector = _settings.Correction.Enabled
            ? new AzureOpenAiCorrector(_openAi!, _settings.Correction, _settings.AzureSpeech.PhraseList)
            : null;

        var injector = new ClipboardTextInjector(Dispatcher, _settings.Injection.ClipboardRestoreDelayMs);

        _pipeline = new DictationPipeline(_audio, stt, corrector, injector, _stats!, _settings);

        // Pipeline vyvolává události z pracovních vláken, UI se aktualizuje přes dispatcher.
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

        // Hook callback jen zařadí práci do fronty dispatcheru a hned se vrátí (limit LowLevelHooksTimeout).
        // Obě události jdou přes stejnou frontu, takže krátké ťuknutí nemůže zpracovat puštění dřív než stisk.
        var pipeline = _pipeline;
        _hook = new LowLevelKeyboardHook(HotkeyChord.Parse(_settings.Hotkey.Keys), _settings.Hotkey.Suppress);
        _hook.Pressed += (_, _) => Dispatcher.InvokeAsync(pipeline.BeginRecording);
        _hook.Released += (_, _) => Dispatcher.InvokeAsync(() => Task.Run(pipeline.EndRecordingAsync));
    }

    private void CreateTray()
    {
        var menu = new ContextMenu();
        var open = CreateMenuItem("Otevřít Talu", ShowMainWindow);
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        menu.Items.Add(CreateMenuItem("Vrátit overlay na výchozí místo", () => _overlay?.ResetPosition()));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Ukončit", Shutdown));

        _tray = new TaskbarIcon
        {
            ToolTipText = "Tala, diktování",
            ContextMenu = menu,
            Icon = LoadTrayIcon(),
        };
        _tray.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
        _tray.ForceCreate();
    }

    public static readonly Uri IconUri = new("pack://application:,,,/Assets/tala.ico");

    /// <summary>Velikost malé ikony podle DPI, ať Windows ikonu neškáluje a není rozmazaná.</summary>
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
            // Pozice je jen pohodlí, diktování kvůli ní nesmí spadnout.
            _overlay?.SetState(DictationState.Error, $"Pozici se nepodařilo uložit: {ex.Message}");
        }
    }

    private void ShowMainWindow()
    {
        if (_stats is null) return;

        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(_stats, _settings, () => _overlay?.ResetPosition(), Restart);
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
        _hook?.Dispose();
        _pipeline?.Dispose();
        _audio?.Dispose();
        _openAi?.Dispose();
        _tray?.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }
}
