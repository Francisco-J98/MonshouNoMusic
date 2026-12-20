using System;

namespace MonshouNoMusic.Audio.Decoding;

/// <summary>
/// Convierte PCM entrelazado de N canales a estéreo entrelazado sin asignaciones.
/// Mono se duplica; 3+ canales se mezclan con coeficientes ITU-R BS.775 (orden WAVE/FLAC:
/// FL, FR, FC, LFE, BL, BR, SL, SR). El LFE se descarta.
/// </summary>
public static class StereoMapper
{
    private const float Center = 0.70710677f;
    private const float Surround = 0.70710677f;

    /// <returns>Frames escritos (= frames de entrada).</returns>
    public static int ToStereo(ReadOnlySpan<float> source, int channels, Span<float> stereo)
    {
        int frames = source.Length / channels;
        if (stereo.Length < frames * 2)
        {
            frames = stereo.Length / 2;
        }

        switch (channels)
        {
            case 2:
                source[..(frames * 2)].CopyTo(stereo);
                return frames;
            case 1:
                for (int i = 0; i < frames; i++)
                {
                    float v = source[i];
                    stereo[2 * i] = v;
                    stereo[(2 * i) + 1] = v;
                }

                return frames;
            default:
                // Normalización para evitar clipping tras la suma.
                float norm = 1f / (1f + Center + (channels >= 5 ? Surround : 0f) + (channels >= 7 ? Surround : 0f));
                for (int i = 0, s = 0; i < frames; i++, s += channels)
                {
                    float l = source[s];
                    float r = source[s + 1];
                    float c = source[s + 2] * Center;
                    float sl = 0f;
                    float sr = 0f;
                    if (channels >= 5)
                    {
                        sl += source[s + 4] * Surround;
                        sr += channels >= 6 ? source[s + 5] * Surround : 0f;
                    }

                    if (channels >= 8)
                    {
                        sl += source[s + 6] * Surround;
                        sr += source[s + 7] * Surround;
                    }

                    stereo[2 * i] = (l + c + sl) * norm;
                    stereo[(2 * i) + 1] = (r + c + sr) * norm;
                }

                return frames;
        }
    }
}
