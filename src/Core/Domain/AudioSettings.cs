using System;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Ganancias de las 10 bandas del ecualizador (31 Hz … 16 kHz), almacenadas inline.</summary>
[InlineArray(BandCount)]
public struct EqualizerGains
{
    public const int BandCount = 10;

    private float _element0;
}

/// <summary>Frecuencias centrales de <c>AudioEffectEQ10</c> de Godot (Hz).</summary>
public static class EqualizerBands
{
    public const float MinGainDb = -60f;
    public const float MaxGainDb = 24f;

    /// <summary>Rango recomendado en UI.</summary>
    public const float UiRangeDb = 12f;

    public static ReadOnlySpan<float> CenterFrequenciesHz => [31f, 62f, 125f, 250f, 500f, 1000f, 2000f, 4000f, 8000f, 16000f];
}

/// <summary>Preset de ecualizador.</summary>
public struct EqualizerPreset
{
    public EqualizerGains Gains;
    public float PreampDb;
}

/// <summary>Ajustes persistentes del motor de audio.</summary>
public sealed record AudioSettings
{
    public float VolumeLinear { get; init; } = 1f;
    public bool GaplessEnabled { get; init; } = true;

    /// <summary>Duración del crossfade en segundos (0 = desactivado). Rango 0–12 s.</summary>
    public float CrossfadeSeconds { get; init; }

    public ReplayGainMode ReplayGainMode { get; init; } = ReplayGainMode.Track;

    /// <summary>Preamplificación ReplayGain (dB).</summary>
    public float ReplayGainPreampDb { get; init; }

    /// <summary>Evitar clipping usando el pico de ReplayGain.</summary>
    public bool ReplayGainPreventClipping { get; init; } = true;

    public bool EqualizerEnabled { get; init; }
    public EqualizerPreset Equalizer { get; init; }

    /// <summary>FPS objetivo del visualizador (60 o 120).</summary>
    public int VisualizerTargetFps { get; init; } = 60;

    /// <summary>Tamaño del buffer de streaming FLAC en segundos.</summary>
    public float StreamingBufferSeconds { get; init; } = 2f;
}
