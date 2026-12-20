using System;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Audio;

/// <summary>
/// Notificaciones del motor. Se invocan desde el hilo de bombeo de audio (no el principal), también
/// con la app en segundo plano: las implementaciones deben ser rápidas y no bloquear.
/// </summary>
public interface IAudioEngineListener
{
    /// <summary>Una pista empezó a sonar (audible). <paramref name="automaticTransition"/> = gapless/crossfade.</summary>
    void OnTrackStarted(Track track, bool automaticTransition);

    /// <summary>La pista terminó y no había otra preparada: el motor queda detenido.</summary>
    void OnQueueEnded(Track lastTrack);

    /// <summary>El motor necesita la siguiente pista para enlazarla sin huecos (llamar a <see cref="IAudioEngine.PrepareNext"/>).</summary>
    void OnNextTrackRequested(Track current);

    void OnStateChanged(PlaybackState previous, PlaybackState current, ErrorCode error);

    /// <summary>Error al cargar/decodificar una pista (el motor intentará continuar con la siguiente).</summary>
    void OnTrackFailed(Track track, ErrorCode error);
}

/// <summary>
/// Motor de reproducción. Implementación (Fase 2): voces alternantes (gapless/crossfade) con backend
/// nativo de Godot o streaming gestionado según <see cref="AudioProperties.Backend"/>.
/// Los métodos son seguros desde cualquier hilo: encolan comandos para el hilo de bombeo de audio,
/// que sigue funcionando con la app en segundo plano.
/// </summary>
public interface IAudioEngine : IDisposable
{
    PlaybackState State { get; }

    /// <summary>Instantánea sin asignaciones, consultable cada frame.</summary>
    PlaybackSnapshot Snapshot { get; }

    float Volume { get; set; }

    bool IsMuted { get; set; }

    /// <summary>Carga y reproduce una pista (detiene o funde la actual según ajustes).</summary>
    Result Play(Track track, double startSeconds = 0);

    /// <summary>Precarga la siguiente pista para transición gapless/crossfade.</summary>
    Result PrepareNext(Track? next);

    void Pause();

    void Resume();

    void Stop();

    /// <summary>Busca a la posición indicada (segundos).</summary>
    Result Seek(double seconds);

    /// <summary>Aplica ajustes (crossfade, gapless, ReplayGain, EQ).</summary>
    void ApplySettings(AudioSettings settings);

    /// <summary>Atenúa temporalmente (ducking) o restaura el volumen. 1 = sin atenuación.</summary>
    void SetDuckingFactor(float factor);

    /// <summary>Registra el receptor de notificaciones (uno; normalmente el controlador de reproducción).</summary>
    void SetListener(IAudioEngineListener? listener);

    /// <summary>Mantenimiento en el hilo principal (p. ej. tareas que exigen nodos). Llamado desde <c>_Process</c>. Zero-GC.</summary>
    void Tick(double deltaSeconds);
}
