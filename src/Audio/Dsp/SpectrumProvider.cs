using System;
using Godot;
using MonshouNoMusic.Audio.Output;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Utils.Numerics;

namespace MonshouNoMusic.Audio.Dsp;

/// <summary>
/// Espectro en bandas logarítmicas a partir de <see cref="AudioEffectSpectrumAnalyzerInstance"/>.
/// Ataque rápido / caída suave independientes del frame-rate (60 o 120 FPS). Zero-GC: los
/// límites de banda se calculan una vez y <see cref="ReadMagnitudes"/> solo escribe en spans.
/// Hilo principal (lo consume el visualizador).
/// </summary>
public sealed class SpectrumProvider : ISpectrumProvider
{
    private const float MinHz = 30f;
    private const float MaxHz = 16000f;
    private const float FloorDb = -72f;
    private const float AttackSeconds = 0.025f;
    private const float ReleaseSeconds = 0.18f;

    private readonly AudioOutputGraph _graph;
    private readonly float[] _edges;
    private readonly float[] _smoothed;
    private AudioEffectSpectrumAnalyzerInstance? _instance;

    public SpectrumProvider(AudioOutputGraph graph, int bandCount = 48)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        ArgumentOutOfRangeException.ThrowIfLessThan(bandCount, 4);
        BandCount = bandCount;
        _edges = new float[bandCount + 1];
        for (int i = 0; i <= bandCount; i++)
        {
            _edges[i] = AudioMath.LogBandFrequency(i, bandCount + 1, MinHz, MaxHz);
        }

        _smoothed = new float[bandCount];
    }

    public int BandCount { get; }

    public int ReadMagnitudes(Span<float> destination, float deltaSeconds)
    {
        _instance ??= AudioServer.GetBusEffectInstance(_graph.MusicBusIndex, AudioBusNames.SpectrumEffectIndex, 0) as AudioEffectSpectrumAnalyzerInstance;
        int count = Math.Min(destination.Length, BandCount);
        if (_instance is null)
        {
            destination[..count].Clear();
            return count;
        }

        float attack = AudioMath.SmoothingFactor(deltaSeconds, AttackSeconds);
        float release = AudioMath.SmoothingFactor(deltaSeconds, ReleaseSeconds);
        for (int i = 0; i < count; i++)
        {
            Vector2 mag = _instance.GetMagnitudeForFrequencyRange(_edges[i], _edges[i + 1], AudioEffectSpectrumAnalyzerInstance.MagnitudeMode.Max);
            float linear = MathF.Max(mag.X, mag.Y);
            float db = AudioMath.LinearToDb(linear);
            float target = Math.Clamp((db - FloorDb) / -FloorDb, 0f, 1f);
            float current = _smoothed[i];
            current = AudioMath.Lerp(current, target, target > current ? attack : release);
            _smoothed[i] = current;
            destination[i] = current;
        }

        return count;
    }
}
