using System;
using Godot;
using MonshouNoMusic.Audio.Decoding;
using MonshouNoMusic.Audio.Output;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Audio.Engine;

/// <summary>Curva de fundido.</summary>
internal enum FadeCurve : byte
{
    Linear = 0,
    EqualPowerIn = 1,
    EqualPowerOut = 2,
}

/// <summary>
/// Una pista cargada y lista (o sonando) en el motor. Propiedad exclusiva del hilo de bombeo
/// salvo durante la carga (hilo del pool), tras la cual se transfiere por la cola de comandos.
/// </summary>
internal sealed class Voice : IDisposable
{
    public const long InvalidPolyId = -1;

    public Voice(Track track, AudioStream nativeStream, double duration, float baseGain)
    {
        Track = track;
        NativeStream = nativeStream;
        Duration = duration;
        BaseGain = baseGain;
    }

    public Voice(Track track, ManagedSource source, ManagedOutputChannel channel, double duration, float baseGain)
    {
        Track = track;
        Source = source;
        Channel = channel;
        Duration = duration;
        BaseGain = baseGain;
    }

    public Track Track { get; }

    public bool IsNative => NativeStream is not null;

    // ---- Nativa (AudioStreamPolyphonic) ----
    public AudioStream? NativeStream { get; }

    public long PolyId = InvalidPolyId;

    /// <summary>Segundos de la pista en el instante <see cref="ClockStart"/>.</summary>
    public double ClockOffset;

    /// <summary>
    /// Reloj de audio del motor (segundos realmente mezclados, ver <c>AudioEngine.AdvanceAudioClock</c>) en el
    /// arranque de la voz nativa. Antes era una marca del reloj de pared: si Android pausaba el driver de audio
    /// (bloqueo/desbloqueo de pantalla) la posición seguía avanzando sin sonido y la pista se cambiaba antes de
    /// terminar, desincronizando la app y la notificación.
    /// </summary>
    public double ClockStart;

    public float LastAppliedDb = float.NaN;

    // ---- Gestionada (generador) ----
    public ManagedSource? Source { get; }

    public ManagedOutputChannel? Channel { get; }

    /// <summary>Frame de la pista correspondiente al primer frame enviado tras el último reinicio.</summary>
    public long StartFrame;

    /// <summary>Frames enviados al generador desde el último reinicio.</summary>
    public long FramesSubmitted;

    /// <summary>El primer frame de esta voz está en el canal detrás de <see cref="QueuedBehindFrames"/> frames de otra voz.</summary>
    public long QueuedBehindFrames;

    // ---- Común ----
    public double Duration { get; }

    /// <summary>Ganancia ReplayGain lineal.</summary>
    public float BaseGain { get; set; }

    /// <summary>La voz está en la salida (sonando o en búfer).</summary>
    public bool IsOutputting;

    /// <summary>Ya se notificó que es audible.</summary>
    public bool AnnouncedAudible;

    /// <summary>La transición hacia esta voz fue automática (gapless/crossfade).</summary>
    public bool AutomaticTransition;

    /// <summary>Se pidió la siguiente pista para esta voz.</summary>
    public bool NextRequested;

    /// <summary>Fin alcanzado (fuente drenada o stream nativo terminado).</summary>
    public bool Finished;

    // Fundido
    public float FadeFrom = 1f;
    public float FadeTo = 1f;
    public double FadeStartSeconds;
    public double FadeDurationSeconds;
    public FadeCurve Curve;
    public bool StopWhenFaded;

    /// <summary>Configura un fundido desde la ganancia actual.</summary>
    public void BeginFade(float to, double nowSeconds, double durationSeconds, FadeCurve curve, bool stopWhenFaded)
    {
        FadeFrom = FadeGainAt(nowSeconds);
        FadeTo = to;
        FadeStartSeconds = nowSeconds;
        FadeDurationSeconds = Math.Max(0, durationSeconds);
        Curve = curve;
        StopWhenFaded = stopWhenFaded;
    }

    public bool IsFadeComplete(double nowSeconds) => nowSeconds - FadeStartSeconds >= FadeDurationSeconds;

    /// <summary>Ganancia de fundido (0–1) en un instante.</summary>
    public float FadeGainAt(double nowSeconds)
    {
        if (FadeDurationSeconds <= 0)
        {
            return FadeTo;
        }

        float t = (float)Math.Clamp((nowSeconds - FadeStartSeconds) / FadeDurationSeconds, 0, 1);
        return Curve switch
        {
            FadeCurve.EqualPowerIn => FadeFrom + ((FadeTo - FadeFrom) * MathF.Sin(t * MathF.PI * 0.5f)),
            FadeCurve.EqualPowerOut => FadeTo + ((FadeFrom - FadeTo) * MathF.Cos(t * MathF.PI * 0.5f)),
            _ => FadeFrom + ((FadeTo - FadeFrom) * t),
        };
    }

    public void Dispose()
    {
        Source?.Dispose();
        NativeStream?.Dispose();
    }
}
