using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumen.Core;

namespace Lumen.Controls;

/// <summary>Hue/saturation disc. Value is fixed at 100 % — brightness has its own slider.</summary>
public sealed class ColorWheel : FrameworkElement
{
    private WriteableBitmap? _bitmap;
    private int _bitmapPixels;
    private double _hue;          // degrees, 0 = red at the top, clockwise
    private double _sat = 1;
    private bool _dragging;

    private static readonly Pen RimPen = FrozenPen(System.Windows.Media.Color.FromArgb(0x40, 255, 255, 255), 1);
    private static readonly Pen ThumbPen = FrozenPen(Colors.White, 3);
    private static readonly Pen ThumbShadowPen = FrozenPen(System.Windows.Media.Color.FromArgb(0x55, 0, 0, 0), 1.5);

    public ColorWheel()
    {
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    /// <summary>Raised only for user interaction (drag / click).</summary>
    public event EventHandler? ColorPicked;

    public Rgb Color => HsvToRgb(_hue, _sat);

    public void SetColor(Rgb c)
    {
        RgbToHs(c, out double h, out double s);
        if (s > 0.004) _hue = h;   // keep the previous hue for greys/white
        _sat = s;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double d = Math.Min(ActualWidth, ActualHeight);
        if (d <= 0) return;
        var rect = new Rect((ActualWidth - d) / 2, (ActualHeight - d) / 2, d, d);
        EnsureBitmap(d);
        if (_bitmap != null) dc.DrawImage(_bitmap, rect);

        var center = new Point(rect.X + d / 2, rect.Y + d / 2);
        dc.DrawEllipse(null, RimPen, center, d / 2 - 0.5, d / 2 - 0.5);

        double r = d / 2;
        double a = (_hue - 90) * Math.PI / 180;
        var p = new Point(center.X + Math.Cos(a) * r * _sat, center.Y + Math.Sin(a) * r * _sat);
        var c = Color;
        var fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        fill.Freeze();
        dc.DrawEllipse(null, ThumbShadowPen, p, 11.5, 11.5);
        dc.DrawEllipse(fill, ThumbPen, p, 9.5, 9.5);
    }

    private void EnsureBitmap(double dipSize)
    {
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        int px = Math.Max(16, (int)Math.Round(dipSize * scale));
        if (_bitmap != null && _bitmapPixels == px) return;

        var bmp = new WriteableBitmap(px, px, 96 * scale, 96 * scale, PixelFormats.Pbgra32, null);
        var pixels = new byte[px * px * 4];
        double r = px / 2.0;
        for (int y = 0; y < px; y++)
        {
            double dy = (y + 0.5 - r) / r;
            for (int x = 0; x < px; x++)
            {
                double dx = (x + 0.5 - r) / r;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double alpha = Math.Clamp((1 - dist) * r + 0.5, 0, 1);   // 1-px anti-aliased edge
                if (alpha <= 0) continue;
                double hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) % 360;
                var c = HsvToRgb(hue, Math.Min(dist, 1));
                int i = (y * px + x) * 4;
                pixels[i + 0] = (byte)(c.B * alpha);
                pixels[i + 1] = (byte)(c.G * alpha);
                pixels[i + 2] = (byte)(c.R * alpha);
                pixels[i + 3] = (byte)(255 * alpha);
            }
        }
        bmp.WritePixels(new Int32Rect(0, 0, px, px), pixels, px * 4, 0);
        bmp.Freeze();
        _bitmap = bmp;
        _bitmapPixels = px;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        _bitmap = null;
        InvalidateVisual();
        base.OnDpiChanged(oldDpi, newDpi);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!Pick(e.GetPosition(this), strict: true)) return;
        _dragging = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging && e.LeftButton == MouseButtonState.Pressed) Pick(e.GetPosition(this), strict: false);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _dragging = false;
        base.OnLostMouseCapture(e);
    }

    private bool Pick(Point pos, bool strict)
    {
        double d = Math.Min(ActualWidth, ActualHeight);
        if (d <= 0) return false;
        double r = d / 2;
        double dx = (pos.X - ActualWidth / 2) / r;
        double dy = (pos.Y - ActualHeight / 2) / r;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (strict && dist > 1.08) return false;
        _hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) % 360;
        _sat = Math.Min(dist, 1);
        InvalidateVisual();
        ColorPicked?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static Pen FrozenPen(System.Windows.Media.Color c, double t)
    {
        var p = new Pen(new SolidColorBrush(c), t);
        p.Freeze();
        return p;
    }

    public static Rgb HsvToRgb(double hueDeg, double s)
    {
        double h = (hueDeg % 360 + 360) % 360 / 60.0;
        int i = (int)Math.Floor(h);
        double f = h - i;
        double p = 1 - s, q = 1 - s * f, t = 1 - s * (1 - f);
        (double r, double g, double b) = (i % 6) switch
        {
            0 => (1.0, t, p),
            1 => (q, 1.0, p),
            2 => (p, 1.0, t),
            3 => (p, q, 1.0),
            4 => (t, p, 1.0),
            _ => (1.0, p, q),
        };
        return new Rgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    public static void RgbToHs(Rgb c, out double hue, out double sat)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        sat = max <= 0 ? 0 : delta / max;
        if (delta <= 0) { hue = 0; return; }
        double h;
        if (max == r) h = 60 * (((g - b) / delta) % 6);
        else if (max == g) h = 60 * ((b - r) / delta + 2);
        else h = 60 * ((r - g) / delta + 4);
        hue = (h + 360) % 360;
    }
}
