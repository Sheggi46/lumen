using System;
using System.Globalization;

namespace Lumen.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);
    public static readonly Rgb White = new(255, 255, 255);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>Parses "#RRGGBB", "RRGGBB", "#RGB" or "RGB".</summary>
    public static bool TryParse(string? text, out Rgb value)
    {
        value = Black;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3)
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length != 6) return false;
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        value = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Rgb Parse(string? text, Rgb fallback) => TryParse(text, out var v) ? v : fallback;
}

public enum EffectMode : byte
{
    Static = 0,
    Breathe = 1,
    Spectrum = 2,
    Rainbow = 3,
    Gradient = 4,
    Comet = 5,
    Twinkle = 6,
    Aurora = 7,
}

public sealed record ModeInfo(EffectMode Mode, string Name, bool UsesColor1, bool UsesColor2, bool Animated,
    string Color1Label = "Цвет 1", string Color2Label = "Цвет 2");

public static class Modes
{
    public static readonly ModeInfo[] All =
    {
        new(EffectMode.Static,   "Статичный", true,  false, false),
        new(EffectMode.Breathe,  "Дыхание",   true,  false, true),
        new(EffectMode.Spectrum, "Спектр",    false, false, true),
        new(EffectMode.Rainbow,  "Радуга",    false, false, true),
        new(EffectMode.Gradient, "Градиент",  true,  true,  true),
        new(EffectMode.Comet,    "Комета",    true,  false, true),
        new(EffectMode.Twinkle,  "Мерцание",  true,  true,  true, "Звёзды", "Фон"),
        new(EffectMode.Aurora,   "Аврора",    true,  true,  true),
    };

    public static ModeInfo Get(EffectMode mode)
    {
        int i = (int)mode;
        return i >= 0 && i < All.Length ? All[i] : All[0];
    }

    public static bool IsDefined(int value) => value >= 0 && value < All.Length;
}

/// <summary>Full lighting state exactly as the controller receives it.</summary>
public readonly record struct LedState(
    bool Power,
    EffectMode Mode,
    byte Brightness,
    byte Speed,
    Rgb Color1,
    Rgb Color2,
    ushort LedCount)
{
    public const int PayloadLength = 12;

    public byte[] ToPayload() => new[]
    {
        (byte)(Power ? 1 : 0), (byte)Mode, Brightness, Speed,
        Color1.R, Color1.G, Color1.B,
        Color2.R, Color2.G, Color2.B,
        (byte)(LedCount & 0xFF), (byte)(LedCount >> 8),
    };

    public static LedState FromPayload(ReadOnlySpan<byte> p)
    {
        if (p.Length < PayloadLength) throw new ArgumentException("Payload too short", nameof(p));
        return new LedState(p[0] != 0, (EffectMode)p[1], p[2], p[3],
            new Rgb(p[4], p[5], p[6]), new Rgb(p[7], p[8], p[9]),
            (ushort)(p[10] | (p[11] << 8)));
    }

    /// <summary>UI brightness 0..100 % → PWM byte with a perceptual (square) curve.</summary>
    public static byte BrightnessToByte(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (percent == 0) return 0;
        double v = 255.0 * Math.Pow(percent / 100.0, 2.0);
        return (byte)Math.Clamp((int)Math.Round(v), 1, 255);
    }

    /// <summary>UI speed 0..100 % → device speed byte.</summary>
    public static byte SpeedToByte(int percent) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(percent, 0, 100) * 2.55), 0, 255);
}
