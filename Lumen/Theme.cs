using System.Windows;
using System.Windows.Media;

namespace Lumen;

/// <summary>
/// Accent brushes that follow the live lighting colour.
/// Styles reach them through {Binding …, Source={x:Static l:Theme.Instance}} rather than
/// resources: WPF freezes Freezables used as style/resource values, and a frozen brush
/// could not be recoloured. Brush instances never change, only their colours do.
/// </summary>
public sealed class Theme
{
    public static Theme Instance { get; } = new();

    private static readonly Color Initial = Color.FromRgb(0x8A, 0xB4, 0xFF);

    public SolidColorBrush Accent { get; } = new(Initial);

    public SolidColorBrush AccentSoft { get; } = new(Color.FromArgb(0xB0, Initial.R, Initial.G, Initial.B));

    public LinearGradientBrush AccentFill { get; } = new(
        new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0x80, Initial.R, Initial.G, Initial.B), 0),
            new GradientStop(Initial, 1),
        },
        new Point(0, 0), new Point(1, 0));

    public void SetAccent(Color c)
    {
        Accent.Color = c;
        AccentSoft.Color = Color.FromArgb(0xB0, c.R, c.G, c.B);
        AccentFill.GradientStops[0].Color = Color.FromArgb(0x80, c.R, c.G, c.B);
        AccentFill.GradientStops[1].Color = c;
    }
}
