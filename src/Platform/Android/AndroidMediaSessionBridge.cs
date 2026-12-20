using System;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// <see cref="IMediaSessionBridge"/> sobre el plugin: <c>PlaybackService</c> (ForegroundService de
/// tipo <c>mediaPlayback</c>) + <c>MediaSessionCompat</c> + notificación MediaStyle con carátula,
/// botones y barra de progreso; AVRCP/auriculares; AudioFocus con ducking.
/// Los comandos entrantes los publica <see cref="AndroidPluginBridge"/>.
/// </summary>
public sealed class AndroidMediaSessionBridge(AndroidPluginBridge plugin) : IMediaSessionBridge
{
    private readonly AndroidPluginBridge _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
    private PlaybackState _lastState = PlaybackState.Stopped;
    private bool _active;
    private bool _keepAlive;

    public bool IsAvailable => true;

    public void Activate()
    {
        if (_active)
        {
            return;
        }

        _active = _plugin.StartPlaybackService();
    }

    /// <summary>
    /// Mantiene vivo el driver de audio de Godot (OpenSL) en segundo plano mientras suena algo. Se deriva
    /// de cada cambio de estado: antes solo se activaba al iniciar el servicio, y una parada intermedia
    /// (p. ej. al cambiar de pista) lo dejaba desactivado para siempre: la pista avanzaba sin sonido.
    /// </summary>
    private void SetKeepAlive(bool enabled)
    {
        if (_keepAlive == enabled)
        {
            return;
        }

        _keepAlive = enabled;
        _plugin.SetKeepAudioAlive(enabled);
    }

    public void Deactivate()
    {
        SetKeepAlive(false);
        if (_active)
        {
            _plugin.StopPlaybackService();
            _active = false;
        }
    }

    public void UpdateNowPlaying(Track track, ReadOnlySpan<byte> artworkPng)
    {
        ArgumentNullException.ThrowIfNull(track);
        long durationMs = (long)track.Audio.Duration.TotalMilliseconds;
        string artist = track.Metadata.Artist.Length > 0 ? track.Metadata.Artist : track.Metadata.EffectiveAlbumArtist;
        _plugin.UpdateMetadata(track.DisplayTitle, artist, track.Metadata.Album, durationMs, artworkPng.IsEmpty ? [] : artworkPng.ToArray());
    }

    public void UpdatePlaybackState(PlaybackState state, double positionSeconds, double durationSeconds, float speed)
    {
        if (state is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Buffering or PlaybackState.Loading)
        {
            Activate();
        }

        SetKeepAlive(state is PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Loading);
        _lastState = state;
        long positionMs = double.IsFinite(positionSeconds) ? (long)(Math.Max(0, positionSeconds) * 1000.0) : 0;
        _plugin.UpdatePlaybackState((int)state, positionMs, speed);
    }

    public bool RequestAudioFocus() => _plugin.RequestAudioFocus();

    public void AbandonAudioFocus() => _plugin.AbandonAudioFocus();

    public void Poll()
    {
        // Las señales del plugin llegan por el hilo de Godot sin necesidad de sondeo.
        _ = _lastState;
    }

    public void Dispose() => Deactivate();
}
