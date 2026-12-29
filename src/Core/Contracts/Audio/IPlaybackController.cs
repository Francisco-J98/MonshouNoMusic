using System;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Audio;

/// <summary>
/// Control de la reproducción para la interfaz: une cola, motor, biblioteca y sesión del sistema. Las
/// pantallas trabajan con este contrato y no conocen la clase que lo implementa (<c>PlaybackController</c>).
/// </summary>
public interface IPlaybackController
{
    /// <summary>
    /// Cola de reproducción. Los cambios hechos a través de esta propiedad vuelven a preparar la siguiente
    /// pista del motor si ya no coincide.
    /// </summary>
    IPlaybackQueue Queue { get; }

    Track? CurrentTrack { get; }

    /// <summary>Velocidad de reproducción vigente (1 = normal).</summary>
    float PlaybackSpeed { get; }

    /// <summary>Estado del temporizador de apagado. Consultable cada frame. Zero-GC.</summary>
    SleepTimerStatus SleepTimer { get; }

    /// <summary>
    /// Se invoca en un hilo del pool cada vez que empieza una pista, también con la app en segundo plano.
    /// </summary>
    Action? TrackStartedInBackground { get; set; }

    /// <summary>Sustituye la cola y empieza a reproducir.</summary>
    void PlayQueue(ReadOnlySpan<TrackId> tracks, int startIndex);

    /// <summary>Salta a una posición de la cola actual y la reproduce.</summary>
    void PlayAt(int queueIndex);

    void TogglePlayPause();

    void Pause();

    void Resume();

    void Stop();

    void Next();

    /// <summary>Pista anterior, o vuelta al principio si la actual ya lleva unos segundos sonando.</summary>
    void Previous();

    /// <summary>Busca a la posición indicada (segundos).</summary>
    void Seek(double seconds);

    /// <summary>Ajustes que afectan al controlador (velocidad y pistas largas). El motor recibe los suyos aparte.</summary>
    void ApplyAudioSettings(AudioSettings settings);

    /// <summary>Pausa la música pasado <paramref name="duration"/>, bajando el volumen en los últimos segundos.</summary>
    void StartSleepTimer(TimeSpan duration);

    /// <summary>Deja terminar la canción que suena y no empieza la siguiente.</summary>
    void SleepAtEndOfTrack();

    void CancelSleepTimer();

    /// <summary>Guarda por dónde va la pista actual si es larga (audiolibro, sesión). No bloquea.</summary>
    void RememberPosition();
}
