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
/// Floating status indicator. It never gets focus (WS_EX_NOACTIVATE), otherwise pasted text would end up
/// in the wrong window. It can be dragged with the mouse: a click does not activate it, so focus stays in the original window.
/// The position is computed and stored in physical pixels (the app is PerMonitorV2; WPF Left/Top in DIP would
/// not match on monitors with different DPI).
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

    // Sizes in DIP. Without content the overlay is a ring with a dot, with content a fixed-width bubble.
    private const double PillHeight = 26;
    private const double PaddingX = 9;
    private const double DotAndGap = 10 + 8;
    private const double LevelWidth = 44; // minimum width of the level meter
    private const double TextSlack = 4; // slack for rounding and font smoothing

    /// <summary>Texts the overlay shows. The bubble width is computed from the longest; longer errors are trimmed.</summary>
    private static readonly string[] KnownLabels = ["Transcribing…", "Correcting…", "Nothing recognized", "Pasted without correction", "Error"];

    private readonly double _expandedWidth;

    private readonly DispatcherTimer _revertTimer;
    private readonly Action<int?, int?> _savePosition;
    private IntPtr _hwnd;

    // Position chosen by the user (top left corner, physical pixels). null = default position.
    private NativeMethods.POINT? _customPosition;

    private bool _dragging;
    private bool _moved;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.POINT _dragStartWindow;

    /// <param name="initialX">Saved position from the settings (physical pixels), null = default.</param>
    /// <param name="savePosition">Called after dragging and after resetting to the default place (null, null).</param>
    public OverlayWindow(int? initialX, int? initialY, Action<int?, int?> savePosition)
    {
        InitializeComponent();
        _savePosition = savePosition;

        // Text and level meter fill the same width next to the dot.
        var contentWidth = Math.Max(LevelWidth, KnownLabels.Max(MeasureLabel) + TextSlack);
        Label.Width = contentWidth;
        LevelTrack.Width = contentWidth;
        _expandedWidth = Math.Ceiling(2 * Pill.BorderThickness.Left + 2 * PaddingX + DotAndGap + contentWidth);
        Label.RenderTransform = new TranslateTransform(0, -OpticalCenterOffset());

        // Fixed window size = the widest state. The window never grows or shrinks; only the bubble inside changes.
        Width = _expandedWidth;
        Height = PillHeight;
        Pill.Height = PillHeight;
        Pill.CornerRadius = new CornerRadius(PillHeight / 2);

        if (initialX is { } x && initialY is { } y)
        {
            var p = new NativeMethods.POINT { X = x, Y = y };
            // Saved position outside all monitors (disconnected monitor) = default position.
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
        // No WS_EX_TRANSPARENT, so the overlay can be grabbed with the mouse. WS_EX_NOACTIVATE guards focus.
        style |= NativeMethods.WS_EX_NOACTIVATE
               | NativeMethods.WS_EX_TOOLWINDOW
               | NativeMethods.WS_EX_LAYERED
               | NativeMethods.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        Reposition();
    }

    /// <summary>Moves the overlay back to the default place and clears the saved position.</summary>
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
                ShowLabel(detail ?? "Transcribing…");
                break;

            case DictationState.Correcting:
                Dot.Fill = Purple;
                Pulse(0.4);
                ShowLabel(detail ?? "Correcting…");
                break;

            case DictationState.Done:
                Dot.Fill = detail is null ? Green : Orange;
                ShowLabel(detail);
                RevertAfter(detail is null ? 700 : 2000);
                break;

            case DictationState.Error:
                Dot.Fill = Orange;
                ShowLabel(detail ?? "Error");
                // A longer error is trimmed to the bubble width; the full text is in the tooltip and the statistics.
                Label.ToolTip = detail;
                RevertAfter(4000);
                break;
        }

        ApplyShape();
    }

    /// <summary>Without content a ring with a dot in the middle, with content a fixed-width bubble with the dot on the left.</summary>
    private void ApplyShape()
    {
        var hasContent = LevelTrack.Visibility == Visibility.Visible || Label.Visibility == Visibility.Visible;
        Pill.Width = hasContent ? _expandedWidth : PillHeight;
        Pill.Padding = hasContent ? new Thickness(PaddingX, 0, PaddingX, 0) : new Thickness(0);
        Inner.HorizontalAlignment = hasContent ? HorizontalAlignment.Left : HorizontalAlignment.Center;
    }

    /// <summary>
    /// How much lower the perceived center of the text is than the center of the line. The line includes room for descenders (g, p),
    /// so text centered on the line looks shifted down. The texts are mostly lowercase, so the average
    /// of cap height and x-height is used (Segoe UI 12 px: about 1.4 px).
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

    /// <summary>Level 0..1. Microphone peaks are low, hence the gain so movement is visible.</summary>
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

        // A user position keeps the top left corner; with longer text the overlay extends to the right.
        if (_customPosition is { } p && _hwnd != IntPtr.Zero)
        {
            MoveTo(p.X, p.Y);
            return;
        }

        // Bottom center of the primary monitor's work area, above the taskbar.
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
