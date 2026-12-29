using System;
using System.Runtime.InteropServices;
using Godot;

namespace MonshouNoMusic.Audio.Output;

/// <summary>
/// Salida PCM gestionada a una frecuencia concreta: un <see cref="AudioStreamPlayer"/> con
/// <see cref="AudioStreamGenerator"/> que suena siempre (sin datos produce silencio). El hilo de
/// bombeo es el ÚNICO productor (<see cref="Push"/>); el hilo de audio de Godot es el consumidor.
/// Tener un canal por frecuencia evita re-muestrear en C# y evita tocar nodos desde hilos de fondo.
/// </summary>
public sealed class ManagedOutputChannel
{
    private readonly AudioStreamGeneratorPlayback _playback;

    internal ManagedOutputChannel(int sampleRate, AudioStreamPlayer player, AudioStreamGeneratorPlayback playback)
    {
        SampleRate = sampleRate;
        Player = player;
        _playback = playback;
        CapacityFrames = playback.GetFramesAvailable();
    }

    public int SampleRate { get; }

    public AudioStreamPlayer Player { get; }

    internal AudioStreamGeneratorPlayback Playback => _playback;

    /// <summary>Capacidad real del buffer del generador (Godot la redondea a potencia de 2).</summary>
    public int CapacityFrames { get; }

    /// <summary>Frames que se pueden empujar ahora.</summary>
    public int FreeFrames => _playback.GetFramesAvailable();

    /// <summary>Frames encolados aún no reproducidos.</summary>
    public int BufferedFrames => Math.Max(0, CapacityFrames - _playback.GetFramesAvailable());

    /// <summary>Indica si algún bloque se quedó sin datos (para diagnóstico).</summary>
    public int Skips => _playback.GetSkips();

    /// <summary>Empuja PCM estéreo entrelazado. Zero-GC (reinterpretación float→Vector2).</summary>
    public bool Push(ReadOnlySpan<float> stereoInterleaved)
    {
        if (stereoInterleaved.IsEmpty)
        {
            return true;
        }

        ReadOnlySpan<Vector2> frames = MemoryMarshal.Cast<float, Vector2>(stereoInterleaved);
        return _playback.PushBuffer(frames);
    }
}
