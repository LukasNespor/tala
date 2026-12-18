using System.Windows;
using Microsoft.Win32;

namespace Tala.App.Theme;

/// <summary>
/// Puts Tokens.Light.xaml or Tokens.Dark.xaml into the application resources by the Windows app mode
/// (Settings, Personalization, Colors) and switches live when the user changes it. All UI uses the tokens through DynamicResource.
/// </summary>
internal static class ThemeManager
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static Application? _app;
    private static ResourceDictionary? _current;
    private static bool? _currentIsDark;

    public static void Initialize(Application app)
    {
        _app = app;
        Apply();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void Shutdown() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    /// <summary>Windows app mode. A missing value (older systems) means light.</summary>
    public static bool IsDark => Registry.GetValue(PersonalizeKey, "AppsUseLightTheme", 1) is int value && value == 0;

    // Raised on a system thread; the change of the app mode comes as the General category.
    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
            _app?.Dispatcher.InvokeAsync(Apply);
    }

    private static void Apply()
    {
        if (_app is null)
            return;

        var dark = IsDark;
        if (_currentIsDark == dark)
            return;

        var dictionary = new ResourceDictionary
        {
            // The assembly name makes the URI work from any entry assembly (tools that host the windows).
            Source = new Uri($"pack://application:,,,/Tala;component/Theme/Tokens.{(dark ? "Dark" : "Light")}.xaml"),
        };
        var merged = _app.Resources.MergedDictionaries;
        if (_current is not null)
            merged.Remove(_current);
        merged.Insert(0, dictionary);
        _current = dictionary;
        _currentIsDark = dark;
    }
}
