using System;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Platform;

/// <summary>
/// Puente con la sesión multimedia del sistema:
/// Android: <c>ForegroundService</c> + <c>MediaSessionCompat</c> (notificación, pantalla de bloqueo,
/// AVRCP, AudioFocus). Desktop: teclas multimedia globales + bandeja del sistema.
/// Los comandos entrantes se publican como <c>MediaCommandEvent</c> y los cambios de foco como
/// <c>AudioFocusChangedEvent</c>.
/// </summary>
public interface IMediaSessionBridge : IDisposable
{
    bool IsAvailable { get; }

    /// <summary>Inicia el servicio en primer plano (Android) / icono de bandeja (desktop).</summary>
    void Activate();

    void Deactivate();

    /// <summary>Actualiza la información "Now Playing". <paramref name="artworkPng"/> puede estar vacío.</summary>
    void UpdateNowPlaying(Track track, ReadOnlySpan<byte> artworkPng);

    /// <summary>Actualiza estado y posición (llamar en cambios de estado o seek, no cada frame).</summary>
    void UpdatePlaybackState(PlaybackState state, double positionSeconds, double durationSeconds, float speed);

    /// <summary>Solicita foco de audio. Devuelve <c>false</c> si el sistema lo denegó (llamada en curso).</summary>
    bool RequestAudioFocus();

    void AbandonAudioFocus();

    /// <summary>Procesa la cola de mensajes nativos en el hilo principal (Zero-GC).</summary>
    void Poll();
}
