using System;
using Godot;
using MonshouNoMusic.Audio.Output;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Audio.Dsp;

/// <summary>
/// Ecualizador de 10 bandas sobre <see cref="AudioEffectEQ10"/> del bus Music, con preamplificación
/// (<see cref="AudioEffectAmplify"/>). El limitador del bus evita la saturación al realzar bandas.
/// Los cambios son simples escrituras de propiedades de recursos: seguros desde cualquier hilo.
/// </summary>
public sealed class GodotEqualizer : IEqualizer
{
    private readonly AudioOutputGraph _graph;
    private EqualizerGains _gains;
    private float _preamp;
    private bool _enabled;

    public GodotEqualizer(AudioOutputGraph graph)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    public int BandCount => EqualizerGains.BandCount;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            AudioServer.SetBusEffectEnabled(_graph.MusicBusIndex, AudioBusNames.EqualizerEffectIndex, value);
            _graph.Preamp.VolumeDb = value ? _preamp : 0f;
        }
    }

    public float PreampDb
    {
        get => _preamp;
        set
        {
            _preamp = Math.Clamp(value, -EqualizerBands.UiRangeDb, EqualizerBands.UiRangeDb);
            if (_enabled)
            {
                _graph.Preamp.VolumeDb = _preamp;
            }
        }
    }

    public float GetBandGainDb(int band)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)band, (uint)BandCount, nameof(band));
        return _gains[band];
    }

    public void SetBandGainDb(int band, float gainDb)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)band, (uint)BandCount, nameof(band));
        float clamped = Math.Clamp(gainDb, EqualizerBands.MinGainDb, EqualizerBands.MaxGainDb);
        _gains[band] = clamped;
        _graph.Equalizer.SetBandGainDb(band, clamped);
    }

    public void ApplyPreset(in EqualizerPreset preset)
    {
        for (int i = 0; i < BandCount; i++)
        {
            SetBandGainDb(i, preset.Gains[i]);
        }

        PreampDb = preset.PreampDb;
    }

    public EqualizerPreset CapturePreset() => new() { Gains = _gains, PreampDb = _preamp };

    /// <summary>Presets integrados (dB por banda 31 Hz … 16 kHz).</summary>
    public static EqualizerPreset BuiltInPreset(string name)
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
