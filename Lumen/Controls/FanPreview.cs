using System;
using System.Windows;
using System.Windows.Media;
using Lumen.Core;

namespace Lumen.Controls;

/// <summary>
/// Live preview of an ARGB fan ring. Geometry is drawn once; each frame only mutates
/// brush colours, so WPF re-composites without re-running layout or OnRender.
/// </summary>
public sealed class FanPreview : FrameworkElement
{
    public const int LedCount = 24;

    private readonly RadialGradientBrush[] _glow = new RadialGradientBrush[LedCount];
    private readonly SolidColorBrush[] _core = new SolidColorBrush[LedCount];
    private readonly Brush _housingFill;
    private readonly Pen _housingPen;
    private readonly Pen _innerPen;
    private readonly Brush _hubFill;
    private readonly Pen _bladePen;

    public FanPreview()
    {
        for (int i = 0; i < LedCount; i++)
        {
            var g = new RadialGradientBrush { GradientOrigin = new Point(0.5, 0.5) };
            g.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
            g.GradientStops.Add(new GradientStop(Colors.Transparent, 0.38));
            g.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            _glow[i] = g;
            _core[i] = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        }

        var housing = new RadialGradientBrush();
        housing.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 255, 255, 255), 0.72));
        housing.GradientStops.Add(new GradientStop(Color.FromArgb(0x24, 255, 255, 255), 0.86));
        housing.GradientStops.Add(new GradientStop(Color.FromArgb(0x08, 255, 255, 255), 1));
        housing.Freeze();
        _housingFill = housing;

        _housingPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), 1));
        _innerPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x1C, 255, 255, 255)), 1));
        _bladePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)), 1.2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        });

        var hub = new RadialGradientBrush();
        hub.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, 0, 0, 0), 0));
        hub.GradientStops.Add(new GradientStop(Color.FromArgb(0x20, 0, 0, 0), 1));
        hub.Freeze();
        _hubFill = hub;

        IsHitTestVisible = false;
    }

    private static Pen Frozen(Pen p) { p.Freeze(); return p; }

    public void SetColors(C3[] leds)
    {
        int count = Math.Min(LedCount, leds.Length);
        for (int i = 0; i < count; i++)
        {
            var c = leds[i];
            byte r = ToByte(c.R), g = ToByte(c.G), b = ToByte(c.B);
            double intensity = Math.Max(r, Math.Max(g, b)) / 255.0;

            var stops = _glow[i].GradientStops;
            stops[0].Color = Color.FromArgb((byte)(intensity * 230), r, g, b);
            stops[1].Color = Color.FromArgb((byte)(intensity * 90), r, g, b);
            stops[2].Color = Color.FromArgb(0, r, g, b);

            // Hot white-ish core, dim grey when the LED is dark so the ring stays readable.
            double w = 0.45 * intensity;
            _core[i].Color = Color.FromArgb(
                (byte)(46 + intensity * 209),
                (byte)(r + (255 - r) * w), (byte)(g + (255 - g) * w), (byte)(b + (255 - b) * w));
        }
    }

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double size = Math.Min(w, h);
        if (size <= 0) return;

        var c = new Point(w / 2, h / 2);
        double ringR = size / 2 - 30;                // LED ring radius
        double glowR = Math.Max(12, size * 0.085);

        // Housing
        dc.DrawEllipse(_housingFill, _housingPen, c, ringR + 22, ringR + 22);
        dc.DrawEllipse(null, _innerPen, c, ringR - 20, ringR - 20);

        // Stylised blades
        double hubR = ringR * 0.36;
        for (int i = 0; i < 7; i++)
        {
            double a = i * Math.PI * 2 / 7;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                var start = new Point(c.X + Math.Cos(a) * hubR, c.Y + Math.Sin(a) * hubR);
                var end = new Point(c.X + Math.Cos(a + 0.9) * (ringR - 26), c.Y + Math.Sin(a + 0.9) * (ringR - 26));
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(ringR * 0.75, ringR * 0.75), 0, false, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, _bladePen, geo);
        }
        dc.DrawEllipse(_hubFill, _innerPen, c, hubR, hubR);

        // LEDs: glow first, cores on top
        for (int i = 0; i < LedCount; i++)
        {
            double a = -Math.PI / 2 + i * Math.PI * 2 / LedCount;
            var p = new Point(c.X + Math.Cos(a) * ringR, c.Y + Math.Sin(a) * ringR);
            dc.DrawEllipse(_glow[i], null, p, glowR, glowR);
        }
        for (int i = 0; i < LedCount; i++)
        {
            double a = -Math.PI / 2 + i * Math.PI * 2 / LedCount;
            var p = new Point(c.X + Math.Cos(a) * ringR, c.Y + Math.Sin(a) * ringR);
            dc.DrawEllipse(_core[i], null, p, 3.6, 3.6);
        }
    }
}
