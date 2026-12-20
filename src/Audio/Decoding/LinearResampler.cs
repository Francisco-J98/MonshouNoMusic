using System;

namespace MonshouNoMusic.Audio.Decoding;

/// <summary>
/// Remuestreador estéreo streaming por interpolación lineal (estado entre bloques, sin
/// asignaciones). Solo se usa para frecuencias poco comunes sin canal de salida propio; las
/// habituales (44.1/48/88.2/96/176.4/192/32/22.05 kHz) se reproducen sin remuestrear en C#.
/// </summary>
internal sealed class LinearResampler
{
    private readonly double _step;
    private double _position;
    private float _lastL;
    private float _lastR;

    public LinearResampler(int inputRate, int outputRate)
    {
        _step = (double)inputRate / outputRate;
    }

    /// <summary>Frames de salida máximos para <paramref name="inputFrames"/> de entrada.</summary>
    public int MaxOutputFrames(int inputFrames) => (int)Math.Ceiling((inputFrames + 1) / _step) + 2;

    public void Reset()
    {
        _position = 0;
    }

    /// <returns>Frames escritos en <paramref name="output"/>.</returns>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int inFrames = input.Length / 2;
        if (inFrames == 0)
        {
            return 0;
        }

        int written = 0;
        int maxOut = output.Length / 2;

        // Coordenadas del bloque actual; el índice -1 es el último frame del bloque anterior
        double pos = _position;
        while (written < maxOut)
        {
            int i0 = (int)Math.Floor(pos);
            if (i0 + 1 >= inFrames)
            {
                break;
            }

            float frac = (float)(pos - i0);
            float l0;
            float r0;
            if (i0 < 0)
            {
                l0 = _lastL;
                r0 = _lastR;
            }
            else
            {
                l0 = input[2 * i0];
                r0 = input[(2 * i0) + 1];
            }

            float l1 = input[2 * (i0 + 1)];
            float r1 = input[(2 * (i0 + 1)) + 1];
            output[2 * written] = l0 + ((l1 - l0) * frac);
            output[(2 * written) + 1] = r0 + ((r1 - r0) * frac);
            written++;
            pos += _step;
        }

        // Guardar el último frame y la posición relativa al siguiente bloque.
        _lastL = input[2 * (inFrames - 1)];
        _lastR = input[(2 * (inFrames - 1)) + 1];
        _position = pos - inFrames;
        return written;
    }
}
