using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Tala.App.Interop;
using Tala.Core.Model;

namespace Tala.App.Overlay;

/// <summary>
/// Floating status indicator: a dark pill with a dot while idle, red dot, level bars and elapsed time while recording,
/// a spinner while processing and an icon with a short text when done. It never gets focus (WS_EX_NOACTIVATE), otherwise pasted text would end up
/// in the wrong window. It can be dragged with the mouse: a click does not activate it, so focus stays in the original window.
/// The position is computed and stored in physical pixels (the app is PerMonitorV2; WPF Left/Top in DIP would
/// not match on monitors with different DPI).
/// </summary>
public partial class OverlayWindow : Window
{
    private static readonly Brush Grey = Freeze(Color.FromRgb(0x9E, 0x9E, 0x9E));
    private static readonly Brush Red = Freeze(Color.FromRgb(0xFF, 0x4D, 0x4F));
    private static readonly Brush BarRed = Freeze(Color.FromRgb(0xFF, 0x6B, 0x6B));
    private static readonly Brush Green = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush Amber = Freeze(Color.FromRgb(0xF0, 0xB8, 0x60));
    private static readonly Brush Coral = Freeze(Color.FromRgb(0xFF, 0x8A, 0x80));

    private const int DragThresholdPx = 3;

    // Sizes in DIP. Without content the overlay is a circle with a dot, with content a pill as wide as its content.
    private const double PillHeight = 36;
    private const double PaddingLeft = 10;
    private const double PaddingRight = 16;
    private const double IndicatorAndGap = 16 + 10;
    private const double TextSlack = 4; // slack for rounding and font smoothing

    // Room around the pill for the drop shadow; transparent and outside the visible pill.
    private const double ShadowMargin = 14;

    // Level meter: bars that scroll left with each audio buffer.
    private const int BarCount = 8;
    private const double BarWidth = 3;
    private const double BarGap = 2;
    private const double BarMinHeight = 3;
    private const double BarMaxHeight = 18;

    // Time constant of the bar smoothing. Based on elapsed time, so the motion is the same at 60 Hz and 100+ Hz.
    private static readonly TimeSpan LevelSmoothing = TimeSpan.FromMilliseconds(40);

    /// <summary>Texts the overlay shows. The window width is computed from the longest; longer errors are trimmed.</summary>
    private static readonly string[] KnownLabels = ["Transcribing", "Correcting", "Nothing recognized", "Pasted without correction", "Copied to the clipboard", "Error"];

    private readonly double _maxPillWidth;

    private readonly DispatcherTimer _revertTimer;
    private readonly DispatcherTimer _elapsedTimer;
    // Levels 0..1: targets come with each audio buffer (about 20 per second), shown ones follow them every frame.
    private readonly double[] _targetLevels = new double[BarCount];
    private readonly double[] _shownLevels = new double[BarCount];
    private TimeSpan? _lastFrame;
    private DateTime _recordingStarted;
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

        for (var i = 0; i < BarCount; i++)
        {
            Bars.Children.Add(new Rectangle
            {
                Width = BarWidth,
                Height = BarMinHeight,
                RadiusX = BarWidth / 2,
                RadiusY = BarWidth / 2,
                Fill = BarRed,
                Margin = new Thickness(i == 0 ? 0 : BarGap, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        // The window is as wide as the widest state, so it never moves or resizes. The pill inside is only as wide as its
        // content and stays centered; the label is limited to the room the window has, longer errors are trimmed.
        var levelWidth = BarCount * BarWidth + (BarCount - 1) * BarGap + Elapsed.Margin.Left + MeasureText("0:00", Elapsed) + TextSlack;
        var contentWidth = Math.Max(levelWidth, KnownLabels.Max(t => MeasureText(t, Label)) + TextSlack);
        Label.MaxWidth = contentWidth;
        _maxPillWidth = Math.Ceiling(2 * Pill.BorderThickness.Left + PaddingLeft + PaddingRight + IndicatorAndGap + contentWidth);
        Label.RenderTransform = new TranslateTransform(0, -OpticalCenterOffset());

        // Fixed window size = the widest state plus the shadow. The window never grows or shrinks; only the pill inside changes.
        Width = _maxPillWidth + 2 * ShadowMargin;
        Height = PillHeight + 2 * ShadowMargin;
        Pill.Height = PillHeight;
        Pill.CornerRadius = new CornerRadius(PillHeight / 2);

        _elapsedTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(250) };
        _elapsedTimer.Tick += (_, _) => ShowElapsed();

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

    protected override void OnClosed(EventArgs e)
    {
        // CompositionTarget.Rendering is static; an attached handler would keep the window alive.
        StopLevelAnimation();
        base.OnClosed(e);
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
        StopLevelAnimation();
        _elapsedTimer.Stop();
        Dot.BeginAnimation(OpacityProperty, null);
        SpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        Pill.Opacity = 1;
        Halo.Visibility = Visibility.Collapsed;
        Dot.Visibility = Visibility.Collapsed;
        Spinner.Visibility = Visibility.Collapsed;
        StatusIcon.Visibility = Visibility.Collapsed;
        Level.Visibility = Visibility.Collapsed;
        Label.ToolTip = null;

        switch (state)
        {
            case DictationState.Idle:
                ShowDot(Grey);
                Pill.Opacity = 0.55;
                ShowLabel(null);
                break;

            case DictationState.Recording:
                ShowDot(Red);
                Halo.Visibility = Visibility.Visible;
                Pulse(0.6);
                Array.Clear(_targetLevels);
                Array.Clear(_shownLevels);
                ShowLevels();
                StartLevelAnimation();
                _recordingStarted = DateTime.UtcNow;
                ShowElapsed();
                _elapsedTimer.Start();
                Level.Visibility = Visibility.Visible;
                ShowLabel(null);
                break;

            case DictationState.Transcribing:
                Spin();
                ShowLabel(detail ?? "Transcribing");
                break;

            case DictationState.Correcting:
                Spin();
                ShowLabel(detail ?? "Correcting");
                break;

            case DictationState.Done:
                // No detail = pasted as planned. A detail ("Pasted without correction", "Nothing recognized",
                // "Copied to the clipboard") means the user may need to act, so it stays longer.
                ShowIcon(detail is null ? "Icon.Check" : "Icon.Warning", detail is null ? Green : Amber);
                ShowLabel(detail ?? "Pasted");
                RevertAfter(detail is null ? 1200 : 2500);
                break;

            case DictationState.Error:
                ShowIcon("Icon.Warning", Coral);
                ShowLabel(detail ?? "Error");
                // A longer error is trimmed to the pill width; the full text is in the tooltip and the statistics.
                Label.ToolTip = detail;
                RevertAfter(4000);
                break;
        }

        ApplyShape();
    }

    /// <summary>
    /// Without content a circle with a dot in the middle, with content a pill as wide as the indicator and text.
    /// The pill is centered in the window, so it grows and shrinks around the same center.
    /// </summary>
    private void ApplyShape()
    {
        var hasContent = Level.Visibility == Visibility.Visible || Label.Visibility == Visibility.Visible;
        Pill.Width = hasContent ? double.NaN : PillHeight;
        Pill.Padding = hasContent ? new Thickness(PaddingLeft, 0, PaddingRight, 0) : new Thickness(0);
        Inner.HorizontalAlignment = HorizontalAlignment.Center;
    }

    private void ShowDot(Brush fill)
    {
        Dot.Fill = fill;
        Dot.Visibility = Visibility.Visible;
    }

    private void ShowIcon(string geometryKey, Brush color)
    {
        StatusIcon.Data = (Geometry)FindResource(geometryKey);
        StatusIcon.Foreground = color;
        StatusIcon.Visibility = Visibility.Visible;
    }

    private void Spin()
    {
        Spinner.Visibility = Visibility.Visible;
        var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
        SpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, anim);
    }

    private void ShowElapsed()
    {
        var t = DateTime.UtcNow - _recordingStarted;
        Elapsed.Text = $"{(int)t.TotalMinutes}:{t.Seconds:00}";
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

    private double MeasureText(string text, System.Windows.Controls.TextBlock style)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(style.FontFamily, style.FontStyle, style.FontWeight, style.FontStretch),
            style.FontSize,
            Brushes.White,
            dpi.PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Level 0..1 of the latest audio buffer. Microphone peaks are low, hence the gain so movement is visible.</summary>
    public void SetLevel(float peak)
    {
        if (Level.Visibility != Visibility.Visible) return;
        // The bars scroll left by one with each buffer; the frame loop moves the shown heights towards these targets.
        Array.Copy(_targetLevels, 1, _targetLevels, 0, BarCount - 1);
        _targetLevels[^1] = Math.Clamp(Math.Sqrt(peak) * 1.4, 0, 1);
    }

    /// <summary>Runs only while recording: CompositionTarget.Rendering fires every frame and would keep rendering otherwise.</summary>
    private void StartLevelAnimation()
    {
        _lastFrame = null;
        CompositionTarget.Rendering += OnRenderingFrame;
    }

    private void StopLevelAnimation() => CompositionTarget.Rendering -= OnRenderingFrame;

    private void OnRenderingFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var dt = _lastFrame is { } last ? now - last : TimeSpan.Zero;
        _lastFrame = now;
        // Rendering can fire more than once per frame with the same time; nothing to move then.
        if (dt <= TimeSpan.Zero)
            return;

        var follow = 1 - Math.Exp(-dt.TotalMilliseconds / LevelSmoothing.TotalMilliseconds);
        for (var i = 0; i < BarCount; i++)
            _shownLevels[i] += (_targetLevels[i] - _shownLevels[i]) * follow;
        ShowLevels();
    }

    private void ShowLevels()
    {
        for (var i = 0; i < BarCount; i++)
            ((Rectangle)Bars.Children[i]).Height = BarMinHeight + (BarMaxHeight - BarMinHeight) * _shownLevels[i];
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

        // Bottom center of the primary monitor's work area, the pill 16 DIP above the taskbar (the window adds the shadow margin).
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Bottom - Height - 16 + ShadowMargin;
    }

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
