using System.Windows.Media;

namespace CtrlWheel;

/// <summary>The section highlight. The default is #314B8E; the tray can change it.</summary>
internal static class AccentPaint
{
    public static Color Base { get; private set; }
    public static Color Deep { get; private set; }
    public static Color Light { get; private set; }

    static AccentPaint() => Apply(Color.FromRgb(0x31, 0x4B, 0x8E));

    public static void ApplyHex(string? hex) => Apply(Parse(hex));

    public static void Apply(Color c)
    {
        Base = c;
        Deep = Mix(c, Colors.Black, 0.32);
        Light = Mix(c, Colors.White, 0.42);
    }

    public static string Normalize(string? hex)
    {
        hex = (hex ?? "").Trim().TrimStart('#');
        if (hex.Length == 6 && IsHex(hex)) return hex.ToUpperInvariant();
        return "314B8E";
    }

    public static Color Parse(string? hex)
    {
        hex = Normalize(hex);
        return Color.FromRgb(
            Convert.ToByte(hex[..2], 16),
            Convert.ToByte(hex.Substring(2, 2), 16),
            Convert.ToByte(hex.Substring(4, 2), 16));
    }

    public static string ToHex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        double h = 0;
        if (d > 1e-6)
        {
            if (max == r) h = ((g - b) / d) % 6;
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
            if (h < 0) h += 1;
        }
        double s = max <= 0 ? 0 : d / max;
        return (h, s, max);
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = (h % 1 + 1) % 1;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s;
        double x = c * (1 - Math.Abs(h * 6 % 2 - 1));
        double m = v - c;
        double r, g, b;
        int i = (int)(h * 6) % 6;
        switch (i)
        {
            case 0: r = c; g = x; b = 0; break;
            case 1: r = x; g = c; b = 0; break;
            case 2: r = 0; g = c; b = x; break;
            case 3: r = 0; g = x; b = c; break;
            case 4: r = x; g = 0; b = c; break;
            default: r = c; g = 0; b = x; break;
        }
        return Color.FromRgb(Ch(r + m), Ch(g + m), Ch(b + m));
    }

    static bool IsHex(string s)
    {
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    static byte Ch(double x) => (byte)Math.Clamp(Math.Round(x * 255), 0, 255);

    static Color Mix(Color a, Color b, double t)
    {
        byte Mix1(byte x, byte y) => (byte)Math.Clamp(Math.Round(x + (y - x) * t), 0, 255);
        return Color.FromRgb(Mix1(a.R, b.R), Mix1(a.G, b.G), Mix1(a.B, b.B));
    }
}
