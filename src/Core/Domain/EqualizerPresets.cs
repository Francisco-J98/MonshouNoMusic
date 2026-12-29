using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Preajustes integrados del ecualizador (dB por banda, 31 Hz … 16 kHz). Datos puros, sin motor.</summary>
public static class EqualizerPresets
{
    /// <summary>Preajuste por nombre; un nombre desconocido devuelve el plano.</summary>
    public static EqualizerPreset Get(string name)
    {
        ReadOnlySpan<float> values = name switch
        {
            "Bass" => [6f, 5f, 4f, 2f, 0f, 0f, 0f, 0f, 0f, 0f],
            "Treble" => [0f, 0f, 0f, 0f, 0f, 1f, 2f, 4f, 5f, 6f],
            "Vocal" => [-2f, -2f, -1f, 1f, 3f, 4f, 3f, 1f, 0f, -1f],
            "Rock" => [4f, 3f, 2f, 0f, -1f, -1f, 1f, 3f, 4f, 4f],
            "Electronic" => [5f, 4f, 1f, 0f, -2f, 1f, 0f, 2f, 4f, 5f],
            "Classical" => [3f, 2f, 1f, 0f, 0f, 0f, -1f, -1f, 1f, 2f],
            "Loudness" => [5f, 3f, 0f, 0f, -1f, 0f, -1f, 0f, 3f, 4f],
            _ => [0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f],
        };

        var preset = new EqualizerPreset();
        float max = 0f;
        for (int i = 0; i < EqualizerGains.BandCount; i++)
        {
            preset.Gains[i] = values[i];
            max = Math.Max(max, values[i]);
        }

        preset.PreampDb = -max * 0.5f; // compensa parte del realce
        return preset;
    }
}
