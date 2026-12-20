using System;

namespace MonshouNoMusic.UI.Theming;

/// <summary>
/// Utilidades de color sin Godot (testeables, sin asignaciones) sobre RGBA8888 empaquetado en
/// <see cref="uint"/> (<c>0xRRGGBBAA</c>, el mismo formato que <c>Color.ToRgba32()</c>).
/// Incluye conversión HSL, luminancia relativa y contraste WCAG 2.x.
/// </summary>
public static class ColorMath
{
    public static uint Pack(byte r, byte g, byte b, byte a = 255) => ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;

    public static byte R(uint rgba) => (byte)(rgba >> 24);

    public static byte G(uint rgba) => (byte)(rgba >> 16);

    public static byte B(uint rgba) => (byte)(rgba >> 8);

    public static byte A(uint rgba) => (byte)rgba;

    public static uint WithAlpha(uint rgba, byte alpha) => (rgba & 0xFFFFFF00u) | alpha;

    /// <summary>Luminancia relativa WCAG (0 = negro, 1 = blanco).</summary>
    public static double RelativeLuminance(uint rgba) =>
        (0.2126 * Linear(R(rgba))) + (0.7152 * Linear(G(rgba))) + (0.0722 * Linear(B(rgba)));

    /// <summary>Contraste WCAG entre dos colores opacos (1..21).</summary>
    public static double ContrastRatio(uint a, uint b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Negro o blanco, el que más contraste dé sobre <paramref name="background"/>.</summary>
    public static uint OnColor(uint background) =>
        ContrastRatio(background, 0x000000FFu) >= ContrastRatio(background, 0xFFFFFFFFu) ? 0x000000FFu : 0xFFFFFFFFu;

    /// <summary>Interpolación lineal por canal (incluido alfa).</summary>
    public static uint Lerp(uint from, uint to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Pack(
            (byte)MathF.Round(R(from) + ((R(to) - R(from)) * t)),
            (byte)MathF.Round(G(from) + ((G(to) - G(from)) * t)),
            (byte)MathF.Round(B(from) + ((B(to) - B(from)) * t)),
            (byte)MathF.Round(A(from) + ((A(to) - A(from)) * t)));
    }

    public static void ToHsl(uint rgba, out float h, out float s, out float l)
    {
        float r = R(rgba) / 255f, g = G(rgba) / 255f, b = B(rgba) / 255f;
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        l = (max + min) * 0.5f;
        float d = max - min;
        if (d < 1e-6f)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
        if (max == r)
        {
            h = ((g - b) / d) + (g < b ? 6f : 0f);
        }
        else if (max == g)
        {
            h = ((b - r) / d) + 2f;
        }
        else
        {
            h = ((r - g) / d) + 4f;
        }

        h /= 6f;
    }

    public static uint FromHsl(float h, float s, float l, byte alpha = 255)
    {
        h -= MathF.Floor(h);
        s = Math.Clamp(s, 0f, 1f);
        l = Math.Clamp(l, 0f, 1f);
        if (s < 1e-6f)
        {
            byte v = (byte)MathF.Round(l * 255f);
            return Pack(v, v, v, alpha);
        }

        float q = l < 0.5f ? l * (1f + s) : l + s - (l * s);
        float p = (2f * l) - q;
        return Pack(
            (byte)MathF.Round(Hue(p, q, h + (1f / 3f)) * 255f),
            (byte)MathF.Round(Hue(p, q, h) * 255f),
            (byte)MathF.Round(Hue(p, q, h - (1f / 3f)) * 255f),
            alpha);
    }

    /// <summary>
    /// Ajusta la luminosidad del acento (manteniendo tono y saturación) hasta alcanzar
    /// <paramref name="minContrast"/> sobre el fondo. Garantiza legibilidad de acentos extraídos de carátulas.
    /// </summary>
    public static uint EnsureContrast(uint accent, uint background, double minContrast = 3.0)
    {
        if (ContrastRatio(accent, background) >= minContrast)
        {
            return accent;
        }

        ToHsl(accent, out float h, out float s, out float l);
        bool darkBackground = RelativeLuminance(background) < 0.5;
        for (int i = 0; i < 40; i++)
        {
            l = darkBackground ? MathF.Min(1f, l + 0.025f) : MathF.Max(0f, l - 0.025f);
            uint candidate = FromHsl(h, s, l, A(accent));
            if (ContrastRatio(candidate, background) >= minContrast)
            {
                return candidate;
            }
        }

        return darkBackground ? 0xFFFFFFFFu : 0x000000FFu;
    }

    /// <summary>Parsea <c>#RRGGBB</c> o <c>#RRGGBBAA</c>.</summary>
    public static bool TryParseHex(ReadOnlySpan<char> text, out uint rgba)
    {
        rgba = 0;
        text = text.Trim();
        if (text.Length > 0 && text[0] == '#')
        {
            text = text[1..];
        }

        if ((text.Length != 6 && text.Length != 8) ||
            !uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }

        rgba = text.Length == 6 ? (value << 8) | 0xFF : value;
        return true;
    }

    private static double Linear(byte channel)
    {
        double c = channel / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static float Hue(float p, float q, float t)
    {
        if (t < 0f)
        {
            t += 1f;
        }

        if (t > 1f)
        {
            t -= 1f;
        }

        if (t < 1f / 6f)
        {
            return p + ((q - p) * 6f * t);
        }

        if (t < 0.5f)
        {
            return q;
        }

        if (t < 2f / 3f)
        {
            return p + ((q - p) * ((2f / 3f) - t) * 6f);
        }

        return p;
    }
}
