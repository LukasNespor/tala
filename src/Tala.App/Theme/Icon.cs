using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tala.App.Theme;

/// <summary>
/// Stroke icon drawn from a geometry in a 24 × 24 box (the shapes in Icons.xaml). The stroke takes the inherited Foreground,
/// so the icon follows the text color of its button or navigation item. The template is the implicit style in Styles.xaml.
/// </summary>
public sealed class Icon : Control
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon));

    static Icon()
    {
        FocusableProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
    }

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }
}
