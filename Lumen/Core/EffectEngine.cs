using System;

namespace Lumen.Core;

public struct C3
{
    public double R, G, B;

    public C3(double r, double g, double b) { R = r; G = g; B = b; }

    public static C3 From(Rgb c) => new(c.R, c.G, c.B);
    public static C3 operator *(C3 a, double k) => new(a.R * k, a.G * k, a.B * k);
    public static C3 operator +(C3 a, C3 b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
    public static C3 Lerp(C3 a, C3 b, double t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    public double Max => Math.Max(R, Math.Max(G, B));
    public bool Near(C3 o) => Math.Abs(R - o.R) < 0.5 && Math.Abs(G - o.G) < 0.5 && Math.Abs(B - o.B) < 0.5;

    public static C3 Hsv(double hue256, double s = 1, double v = 255)
    {
        double h = (hue256 % 256 + 256) % 256 / 256.0 * 6.0;
        int i = (int)h;
        double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return (i % 6) switch
        {
            0 => new C3(v, t, p),
            1 => new C3(q, v, p),
            2 => new C3(p, v, t),
            3 => new C3(p, q, v),
            4 => new C3(t, p, v),
            _ => new C3(v, p, q),
        };
    }
}

/// <summary>
/// On-screen twin of the firmware renderer: same modes, speed curve, smoothing and timing,
/// so the preview matches what the fans show.
/// </summary>
public sealed class EffectEngine
{
    private readonly int _n;
    private readonly C3[] _buf;
    private readonly Random _rng = new();
    private double _phase;
    private double _level;
    private C3 _c1, _c2;
    private bool _init;
    private EffectMode _mode;
    private int _cometLast;

    public EffectEngine(int ledCount)
    {
        _n = Math.Max(1, ledCount);
        _buf = new C3[_n];
        Output = new C3[_n];
    }

    public LedState Target { get; set; }

    /// <summary>Displayed colours, brightness applied (0..255).</summary>
    public C3[] Output { get; }

    /// <summary>Average colours before brightness — used for the UI accent and aura.</summary>
    public C3 Average { get; private set; }
    public C3 AverageA { get; private set; }
    public C3 AverageB { get; private set; }

    /// <summary>0..1, perceptual (matches the brightness slider position).</summary>
    public double Visibility => Math.Sqrt(Math.Clamp(_level / 255.0, 0, 1));

    /// <summary>True when nothing on screen will change until <see cref="Target"/> changes.</summary>
    public bool Settled { get; private set; }

    public void Step(double dtSeconds)
    {
        var t = Target;
        var tc1 = C3.From(t.Color1);
        var tc2 = C3.From(t.Color2);
        if (!_init)
        {
            _c1 = tc1;
            _c2 = tc2;
            _level = 0;
            _mode = t.Mode;
            _init = true;
        }
        if (t.Mode != _mode)
        {
            _mode = t.Mode;
            Array.Clear(_buf);
            _cometLast = 0;
        }

        double f = Math.Clamp(dtSeconds * 60.0, 0, 6);   // frames at the device's 60 fps
        double kc = 1 - Math.Pow(1 - 40 / 256.0, f);
        double kl = 1 - Math.Pow(1 - 32 / 256.0, f);

        _c1 = C3.Lerp(_c1, tc1, kc);
        if (_c1.Near(tc1)) _c1 = tc1;
        _c2 = C3.Lerp(_c2, tc2, kc);
        if (_c2.Near(tc2)) _c2 = tc2;

        double tl = t.Power ? t.Brightness : 0;
        _level += (tl - _level) * kl;
        if (Math.Abs(tl - _level) < 0.5) _level = tl;

        bool smoothing = _c1.R != tc1.R || _c1.G != tc1.G || _c1.B != tc1.B ||
                         _c2.R != tc2.R || _c2.G != tc2.G || _c2.B != tc2.B || _level != tl;
        bool animated = Modes.Get(t.Mode).Animated && _level > 0;

        _phase += (16 + t.Speed * 3) * f;
        Render(t, f);

        // Averages over two opposite quarters of the ring stay colourful even for rainbow effects.
        double vis = Visibility;
        C3 sum = default, a = default, b = default;
        int quarter = Math.Max(1, _n / 4);
        int bStart = _n / 2;
        int na = 0, nb = 0;
        for (int i = 0; i < _n; i++)
        {
            var c = _buf[i];
            Output[i] = c * vis;
            sum += c;
            if (i < quarter) { a += c; na++; }
            else if (i >= bStart && i < bStart + quarter) { b += c; nb++; }
        }
        Average = sum * (1.0 / _n);
        AverageA = na > 0 ? a * (1.0 / na) : Average;
        AverageB = nb > 0 ? b * (1.0 / nb) : Average;

        Settled = !smoothing && !animated;
    }

    private void Render(LedState t, double f)
    {
        int n = _n;
        double p = _phase % 65536.0;
        double p8 = p / 256.0;

        switch (t.Mode)
        {
            case EffectMode.Static:
                Array.Fill(_buf, _c1);
                break;

            case EffectMode.Breathe:
            {
                double x = (_phase / 128.0) % 256.0;
                double tri = x < 128 ? x * 2 : (255 - x) * 2;
                double e = tri / 255.0;
                e = e < 0.5 ? 2 * e * e : 1 - Math.Pow(-2 * e + 2, 2) / 2;   // ease in-out quad
                double k = (e * 240 + 15) / 255.0;
                Array.Fill(_buf, _c1 * k);
                break;
            }

            case EffectMode.Spectrum:
                Array.Fill(_buf, C3.Hsv(p8));
                break;

            case EffectMode.Rainbow:
                for (int i = 0; i < n; i++) _buf[i] = C3.Hsv(p8 + i * 256.0 / n);
                break;

            case EffectMode.Gradient:
                for (int i = 0; i < n; i++)
                {
                    double pos = (i * 256.0 / n + p8) % 256.0;
                    double tri = pos < 128 ? pos * 2 : (255 - pos) * 2;
                    _buf[i] = C3.Lerp(_c1, _c2, tri / 255.0);
                }
                break;

            case EffectMode.Comet:
            {
                double fade = Math.Pow(1 - 48 / 256.0, f);
                for (int i = 0; i < n; i++) _buf[i] = _buf[i] * fade;
                int head = Math.Clamp((int)(p / 65536.0 * n), 0, n - 1);
                int j = _cometLast % n;
                int guard = 0;
                while (j != head && guard++ < n) { j = (j + 1) % n; _buf[j] = _c1; }
                _buf[head] = _c1;
                _cometLast = head;
                break;
            }

            case EffectMode.Twinkle:
            {
                var bg = _c2 * (40 / 255.0);
                double k = 1 - Math.Pow(1 - 10 / 256.0, f);
                for (int i = 0; i < n; i++) _buf[i] = C3.Lerp(_buf[i], bg, k);
                double chance = (8 + t.Speed / 3) / 256.0 * f;
                int tries = n / 16 + 1;
                for (int i = 0; i < tries; i++)
                    if (_rng.NextDouble() < chance) _buf[_rng.Next(n)] = _c1;
                break;
            }

            case EffectMode.Aurora:
            {
                double u = _phase / 6000.0;
                for (int i = 0; i < n; i++)
                {
                    double ang = i * Math.PI * 2 / n;
                    double m = 0.5 + 0.5 * Math.Sin(ang * 2 + u) * Math.Cos(ang - u * 0.7 + Math.Sin(u * 0.3) * 2);
                    double lum = 0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(ang * 3 - u * 1.3));
                    _buf[i] = C3.Lerp(_c1, _c2, Math.Clamp(m, 0, 1)) * lum;
                }
                break;
            }

            default:
                Array.Fill(_buf, _c1);
                break;
        }
    }
}
