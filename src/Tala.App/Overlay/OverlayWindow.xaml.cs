using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Tala.App.Interop;
using Tala.Core.Model;

namespace Tala.App.Overlay;

/// <summary>
/// Plovoucí indikátor stavu. Nikdy nedostane fokus (WS_EX_NOACTIVATE), jinak by vložený text skončil
/// ve špatném okně. Myší jde přetáhnout: klik ho neaktivuje, takže fokus zůstane v původním okně.
/// Pozice se počítá a ukládá ve fyzických pixelech (aplikace je PerMonitorV2, WPF Left/Top v DIP by
/// na monitorech s různým DPI nesedělo).
/// </summary>
public partial class OverlayWindow : Window
{
    private static readonly Brush Grey = Freeze(Color.FromRgb(0x9E, 0x9E, 0x9E));
    private static readonly Brush Red = Freeze(Color.FromRgb(0xE5, 0x48, 0x4D));
    private static readonly Brush Blue = Freeze(Color.FromRgb(0x3E, 0x8E, 0xF7));
    private static readonly Brush Purple = Freeze(Color.FromRgb(0x9B, 0x6B, 0xF2));
    private static readonly Brush Green = Freeze(Color.FromRgb(0x30, 0xA4, 0x6C));
    private static readonly Brush Orange = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));

    private const int DragThresholdPx = 3;

    // Rozměry v DIP. Bez obsahu je overlay kroužek s kuličkou, s obsahem bublina pevné šířky.
    private const double PillHeight = 26;
    private const double PaddingX = 9;
    private const double DotAndGap = 10 + 8;
    private const double LevelWidth = 44; // minimální šířka ukazatele hlasitosti
    private const double TextSlack = 4; // rezerva na zaokrouhlení a vyhlazování písma

    /// <summary>Texty, které overlay ukazuje. Podle nejdelšího se počítá šířka bubliny, delší chyby se zkrátí.</summary>
    private static readonly string[] KnownLabels = ["Přepis…", "Korekce…", "Nic nerozpoznáno", "Vloženo bez korekce", "Chyba"];

    private readonly double _expandedWidth;

    private readonly DispatcherTimer _revertTimer;
    private readonly Action<int?, int?> _savePosition;
    private IntPtr _hwnd;

    // Uživatelem zvolená pozice (levý horní roh, fyzické pixely). null = výchozí pozice.
    private NativeMethods.POINT? _customPosition;

    private bool _dragging;
    private bool _moved;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.POINT _dragStartWindow;

    /// <param name="initialX">Uložená pozice z nastavení (fyzické pixely), null = výchozí.</param>
    /// <param name="savePosition">Volá se po přetažení a po návratu na výchozí místo (null, null).</param>
    public OverlayWindow(int? initialX, int? initialY, Action<int?, int?> savePosition)
    {
        InitializeComponent();
        _savePosition = savePosition;

        // Text i ukazatel hlasitosti vyplní stejnou šířku vedle kuličky.
        var contentWidth = Math.Max(LevelWidth, KnownLabels.Max(MeasureLabel) + TextSlack);
        Label.Width = contentWidth;
        LevelTrack.Width = contentWidth;
        _expandedWidth = Math.Ceiling(2 * Pill.BorderThickness.Left + 2 * PaddingX + DotAndGap + contentWidth);
        Label.RenderTransform = new TranslateTransform(0, -OpticalCenterOffset());

        // Pevná velikost okna = nejširší stav. Okno se nikdy nezvětšuje ani nezmenšuje, mění se jen bublina uvnitř.
        Width = _expandedWidth;
        Height = PillHeight;
        Pill.Height = PillHeight;
        Pill.CornerRadius = new CornerRadius(PillHeight / 2);

        if (initialX is { } x && initialY is { } y)
        {
            var p = new NativeMethods.POINT { X = x, Y = y };
            // Uložená pozice mimo všechny monitory (odpojený monitor) = výchozí pozice.
            if (NativeMethods.MonitorFromPoint(p, NativeMethods.MONITOR_DEFAULTTONULL) != IntPtr.Zero)
                _customPosition = p;
        }

        Cursor = Cursors.SizeAll;
        MouseLeftButtonDown += OnDragStart;
        MouseMove += OnDragMove;
        MouseLeftButtonUp += (_, _) => EndDrag();
        LostMouseCapture += (_, _) => EndDrag();
        _revertTimer = new DispatcherTimer();
        _revertTimer.Tick += (_, _) =>
        {
            _revertTimer.Stop();
            SetState(DictationState.Idle, null);
        };

        SetState(DictationState.Idle, null);
        Reposition();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        // Bez WS_EX_TRANSPARENT, aby šel overlay chytit myší. Fokus hlídá WS_EX_NOACTIVATE.
        style |= NativeMethods.WS_EX_NOACTIVATE
               | NativeMethods.WS_EX_TOOLWINDOW
               | NativeMethods.WS_EX_LAYERED
               | NativeMethods.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        Reposition();
    }

    /// <summary>Vrátí overlay na výchozí místo a smaže uloženou pozici.</summary>
    public void ResetPosition()
    {
        _customPosition = null;
        Reposition();
        _savePosition(null, null);
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out _dragStartCursor)
            || !NativeMethods.GetWindowRect(_hwnd, out var rect))
            return;

        _dragStartWindow = new NativeMethods.POINT { X = rect.Left, Y = rect.Top };
        _dragging = true;
        _moved = false;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || !NativeMethods.GetCursorPos(out var cursor))
            return;

        var dx = cursor.X - _dragStartCursor.X;
        var dy = cursor.Y - _dragStartCursor.Y;
        if (!_moved && Math.Abs(dx) < DragThresholdPx && Math.Abs(dy) < DragThresholdPx)
            return;

        _moved = true;
        MoveTo(_dragStartWindow.X + dx, _dragStartWindow.Y + dy);
    }

    private void EndDrag()
    {
        if (!_dragging)
            return;

        _dragging = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();

        if (_moved && NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            _customPosition = new NativeMethods.POINT { X = rect.Left, Y = rect.Top };
            _savePosition(rect.Left, rect.Top);
        }
    }

    private void MoveTo(int x, int y) =>
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

    public void SetState(DictationState state, string? detail)
    {
        _revertTimer.Stop();
        Dot.BeginAnimation(OpacityProperty, null);
        Pill.Opacity = 1;
        LevelTrack.Visibility = Visibility.Collapsed;
        Label.ToolTip = null;

        switch (state)
        {
            case DictationState.Idle:
                Dot.Fill = Grey;
                Pill.Opacity = 0.45;
                ShowLabel(null);
                break;

            case DictationState.Recording:
                Dot.Fill = Red;
                Pulse(0.6);
                LevelBar.Width = 0;
                LevelTrack.Visibility = Visibility.Visible;
                ShowLabel(null);
                break;

            case DictationState.Transcribing:
                Dot.Fill = Blue;
                Pulse(0.4);
                ShowLabel(detail ?? "Přepis…");
                break;

            case DictationState.Correcting:
                Dot.Fill = Purple;
                Pulse(0.4);
                ShowLabel(detail ?? "Korekce…");
                break;

            case DictationState.Done:
                Dot.Fill = detail is null ? Green : Orange;
                ShowLabel(detail);
                RevertAfter(detail is null ? 700 : 2000);
                break;

            case DictationState.Error:
                Dot.Fill = Orange;
                ShowLabel(detail ?? "Chyba");
                // Delší chyba se zkrátí na šířku bubliny, celé znění je v tooltipu a ve statistikách.
                Label.ToolTip = detail;
                RevertAfter(4000);
                break;
        }

        ApplyShape();
    }

    /// <summary>Bez obsahu kroužek s kuličkou uprostřed, s obsahem bublina pevné šířky s kuličkou vlevo.</summary>
    private void ApplyShape()
    {
        var hasContent = LevelTrack.Visibility == Visibility.Visible || Label.Visibility == Visibility.Visible;
        Pill.Width = hasContent ? _expandedWidth : PillHeight;
        Pill.Padding = hasContent ? new Thickness(PaddingX, 0, PaddingX, 0) : new Thickness(0);
        Inner.HorizontalAlignment = hasContent ? HorizontalAlignment.Left : HorizontalAlignment.Center;
    }

    /// <summary>
    /// O kolik je opticky vnímaný střed textu níž než střed řádku. Řádek obsahuje i místo pro dotažnice (g, p),
    /// takže text centrovaný podle řádku vypadá posunutý dolů. Texty jsou převážně malými písmeny, proto se bere
    /// průměr výšky velkých a malých písmen (Segoe UI 12 px: posun asi 1,4 px).
    /// </summary>
    private double OpticalCenterOffset()
    {
        var family = Label.FontFamily;
        var typeface = new Typeface(family, Label.FontStyle, Label.FontWeight, Label.FontStretch);
        if (!typeface.TryGetGlyphTypeface(out var glyphs))
            return 0;

        var size = Label.FontSize;
        var lineHeight = family.LineSpacing * size;
        var baseline = family.Baseline * size;
        var lettersHeight = (glyphs.CapsHeight + glyphs.XHeight) / 2 * size;
        var lettersCenter = baseline - lettersHeight / 2;
        return lettersCenter - lineHeight / 2;
    }

    private double MeasureLabel(string text)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(Label.FontFamily, Label.FontStyle, Label.FontWeight, Label.FontStretch),
            Label.FontSize,
            Brushes.White,
            dpi.PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Úroveň 0..1. Mikrofonní peak je nízký, proto zesílení, ať je pohyb vidět.</summary>
    public void SetLevel(float peak)
    {
        if (LevelTrack.Visibility != Visibility.Visible) return;
        var scaled = Math.Clamp(Math.Sqrt(peak) * 1.4, 0, 1);
        LevelBar.Width = LevelTrack.Width * scaled;
    }

    private void ShowLabel(string? text)
    {
        Label.Text = text ?? "";
        Label.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Pulse(double seconds)
    {
        var anim = new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };
        Dot.BeginAnimation(OpacityProperty, anim);
    }

    private void RevertAfter(int ms)
    {
        _revertTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _revertTimer.Start();
    }

    private void Reposition()
    {
        if (_dragging)
            return;

        // Uživatelská pozice drží levý horní roh, s delším textem se overlay rozšíří doprava.
        if (_customPosition is { } p && _hwnd != IntPtr.Zero)
        {
            MoveTo(p.X, p.Y);
            return;
        }

        // Spodní střed pracovní plochy primárního monitoru, nad taskbarem.
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Bottom - Height - 16;
    }

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
