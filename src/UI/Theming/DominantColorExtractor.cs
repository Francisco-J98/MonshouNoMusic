using System;

namespace MonshouNoMusic.UI.Theming;

/// <summary>
/// Extracción del color dominante "vistoso" de una carátula por cuantización de histograma, sin
/// asignaciones en el heap:
/// <list type="number">
/// <item>Muestreo con paso adaptativo (≤ ~4 096 píxeles analizados, sea cual sea el tamaño).</item>
/// <item>Cuantización a 4 bits por canal → 4 096 cubetas en un <c>stackalloc int[]</c> (16 KiB de pila).</item>
/// <item>Puntuación de cada cubeta = población × (0,25 + saturación) penalizando casi-negro y casi-blanco,
/// para que un fondo negro no gane a un detalle rojo intenso.</item>
/// <item>Segunda pasada: media real de los píxeles de la cubeta ganadora (color exacto, no el centro).</item>
/// </list>
/// Si la imagen es casi monocroma, devuelve la cubeta más poblada (que luego el tema ajusta en contraste).
/// </summary>
public static class DominantColorExtractor
{
    private const int Bins = 4096;
    private const int TargetSamples = 4096;

    /// <param name="rgba8Pixels">Píxeles RGBA8 (4 bytes por píxel) o RGB8 si <paramref name="bytesPerPixel"/> es 3.</param>
    /// <param name="width">Ancho en píxeles.</param>
    /// <param name="height">Alto en píxeles.</param>
    /// <param name="bytesPerPixel">3 (RGB8) o 4 (RGBA8; los píxeles con alfa &lt; 128 se ignoran).</param>
    /// <param name="fallback">Color devuelto si la imagen no es válida o es totalmente transparente.</param>
    public static uint Extract(ReadOnlySpan<byte> rgba8Pixels, int width, int height, int bytesPerPixel = 4, uint fallback = 0x7C5CFFFF)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel is not (3 or 4) || rgba8Pixels.Length < width * height * bytesPerPixel)
        {
            return fallback;
        }

        int step = Math.Max(1, (int)MathF.Sqrt((float)width * height / TargetSamples));
        Span<int> counts = stackalloc int[Bins];
        counts.Clear();
        int sampled = 0;
        for (int y = 0; y < height; y += step)
        {
            int row = y * width * bytesPerPixel;
            for (int x = 0; x < width; x += step)
            {
                int i = row + (x * bytesPerPixel);
                if (bytesPerPixel == 4 && rgba8Pixels[i + 3] < 128)
                {
                    continue; // transparente
                }

                counts[Bin(rgba8Pixels[i], rgba8Pixels[i + 1], rgba8Pixels[i + 2])]++;
                sampled++;
            }
        }

        if (sampled == 0)
        {
            return fallback;
        }

        int bestBin = -1;
        float bestScore = 0;
        int mostPopulated = 0;
        for (int b = 0; b < Bins; b++)
        {
            int c = counts[b];
            if (c == 0)
            {
                continue;
            }

            if (c > counts[mostPopulated])
            {
                mostPopulated = b;
            }

            uint center = BinCenter(b);
            ColorMath.ToHsl(center, out _, out float s, out float l);
            float lightnessPenalty = l < 0.12f || l > 0.92f ? 0.15f : 1f;
            float score = c * (0.25f + s) * lightnessPenalty;
            if (score > bestScore)
            {
                bestScore = score;
                bestBin = b;
            }
        }

        // Exige un mínimo de presencia (0,5 %) para no elegir un píxel aislado.
        if (bestBin < 0 || counts[bestBin] * 200 < sampled)
        {
            bestBin = mostPopulated;
        }

        long sr = 0, sg = 0, sb = 0, n = 0;
        for (int y = 0; y < height; y += step)
        {
            int row = y * width * bytesPerPixel;
            for (int x = 0; x < width; x += step)
            {
                int i = row + (x * bytesPerPixel);
                if (bytesPerPixel == 4 && rgba8Pixels[i + 3] < 128)
                {
                    continue;
                }

                byte r = rgba8Pixels[i], g = rgba8Pixels[i + 1], bl = rgba8Pixels[i + 2];
                if (Bin(r, g, bl) == bestBin)
                {
                    sr += r;
                    sg += g;
                    sb += bl;
                    n++;
                }
            }
        }

        return n == 0 ? BinCenter(bestBin) : ColorMath.Pack((byte)(sr / n), (byte)(sg / n), (byte)(sb / n));
    }

    private static int Bin(byte r, byte g, byte b) => ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);

    private static uint BinCenter(int bin) =>
        ColorMath.Pack((byte)(((bin >> 8) & 0xF) * 16 + 8), (byte)(((bin >> 4) & 0xF) * 16 + 8), (byte)((bin & 0xF) * 16 + 8));
}
