using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MonshouNoMusic.Utils.Numerics;

/// <summary>Funciones matemáticas de audio (inlineables, sin asignaciones).</summary>
public static class AudioMath
{
    /// <summary>Nivel mínimo considerado silencio (-120 dB).</summary>
    public const float SilenceDb = -120f;

    /// <summary>Límites de la ganancia ReplayGain leída de un fichero.</summary>
    public const float MinReplayGainDb = -60f;
    public const float MaxReplayGainDb = 24f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DbToLinear(float db) => db <= SilenceDb ? 0f : MathF.Pow(10f, db / 20f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LinearToDb(float linear) => linear <= 1e-6f ? SilenceDb : 20f * MathF.Log10(linear);

    /// <summary>
    /// Ganancias de crossfade de igual potencia para <paramref name="t"/> ∈ [0,1]
    /// (salida: <c>cos</c>, entrada: <c>sin</c>), mantienen la sonoridad constante.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EqualPowerCrossfade(float t, out float fadeOutGain, out float fadeInGain)
    {
        t = System.Math.Clamp(t, 0f, 1f);
        float angle = t * (MathF.PI * 0.5f);
        fadeOutGain = MathF.Cos(angle);
        fadeInGain = MathF.Sin(angle);
    }

    /// <summary>
    /// Ganancia ReplayGain resultante (lineal) con preamp y prevención de clipping por pico.
    /// Devuelve 1 si no hay ganancia disponible.
    /// </summary>
    public static float ReplayGainLinear(float gainDb, float peak, float preampDb, bool preventClipping)
    {
        if (float.IsNaN(gainDb))
        {
            return DbToLinear(preampDb);
        }

        // La ganancia viene de un tag ajeno: +2000 dB daba infinito, y +60 dB multiplicaba la señal por 1000.
        float linear = DbToLinear(System.Math.Clamp(gainDb, MinReplayGainDb, MaxReplayGainDb) + preampDb);
        if (preventClipping && peak > 0f && !float.IsNaN(peak) && linear * peak > 1f)
        {
            linear = 1f / peak;
        }

        return linear;
    }

    /// <summary>
    /// Coeficiente de suavizado exponencial independiente del frame-rate:
    /// <c>valor = Lerp(valor, objetivo, coef)</c> con constante de tiempo <paramref name="timeConstantSeconds"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothingFactor(float deltaSeconds, float timeConstantSeconds) =>
        timeConstantSeconds <= 0f ? 1f : 1f - MathF.Exp(-deltaSeconds / timeConstantSeconds);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float InverseLerp(float a, float b, float v) => MathF.Abs(b - a) < 1e-12f ? 0f : (v - a) / (b - a);

    /// <summary>Frecuencia (Hz) en escala logarítmica para la banda <paramref name="index"/> de <paramref name="count"/>.</summary>
    public static float LogBandFrequency(int index, int count, float minHz, float maxHz)
    {
        if (count <= 1)
        {
            return minHz;
        }

        float t = (float)index / (count - 1);
        return minHz * MathF.Pow(maxHz / minHz, t);
    }

    /// <summary>Convierte segundos a frames a una frecuencia de muestreo.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long SecondsToFrames(double seconds, int sampleRate) => (long)System.Math.Round(seconds * sampleRate);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double FramesToSeconds(long frames, int sampleRate) => sampleRate <= 0 ? 0 : (double)frames / sampleRate;

    /// <summary>Aplica ganancia in-place a un bloque de muestras (SIMD con <see cref="Vector{T}"/>).</summary>
    public static void ApplyGain(Span<float> samples, float gain)
    {
        if (gain == 1f)
        {
            return;
        }

        int i = 0;
        if (Vector.IsHardwareAccelerated && samples.Length >= Vector<float>.Count)
        {
            var g = new Vector<float>(gain);
            Span<Vector<float>> vectors = MemoryMarshal.Cast<float, Vector<float>>(samples);
            for (int v = 0; v < vectors.Length; v++)
            {
                vectors[v] *= g;
            }

            i = vectors.Length * Vector<float>.Count;
        }

        for (; i < samples.Length; i++)
        {
            samples[i] *= gain;
        }
    }

    /// <summary>Mezcla <paramref name="source"/> sobre <paramref name="destination"/> con ganancia (crossfade).</summary>
    public static void MixInto(Span<float> destination, ReadOnlySpan<float> source, float gain)
    {
        int count = System.Math.Min(destination.Length, source.Length);
        int i = 0;
        if (Vector.IsHardwareAccelerated && count >= Vector<float>.Count)
        {
            var g = new Vector<float>(gain);
            int vectorCount = count / Vector<float>.Count;
            Span<Vector<float>> dst = MemoryMarshal.Cast<float, Vector<float>>(destination[..count]);
            ReadOnlySpan<Vector<float>> src = MemoryMarshal.Cast<float, Vector<float>>(source[..count]);
            for (int v = 0; v < vectorCount; v++)
            {
                dst[v] += src[v] * g;
            }

            i = vectorCount * Vector<float>.Count;
        }

        for (; i < count; i++)
        {
            destination[i] += source[i] * gain;
        }
    }

    /// <summary>Pico absoluto de un bloque.</summary>
    public static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0f;
        int i = 0;
        if (Vector.IsHardwareAccelerated && samples.Length >= Vector<float>.Count)
        {
            Vector<float> max = Vector<float>.Zero;
            ReadOnlySpan<Vector<float>> vectors = MemoryMarshal.Cast<float, Vector<float>>(samples);
            for (int v = 0; v < vectors.Length; v++)
            {
                max = Vector.Max(max, Vector.Abs(vectors[v]));
            }

            for (int lane = 0; lane < Vector<float>.Count; lane++)
            {
                peak = MathF.Max(peak, max[lane]);
            }

            i = vectors.Length * Vector<float>.Count;
        }

        for (; i < samples.Length; i++)
        {
            peak = MathF.Max(peak, MathF.Abs(samples[i]));
        }

        return peak;
    }
}
