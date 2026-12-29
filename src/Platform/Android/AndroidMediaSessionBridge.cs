using System;
using System.Diagnostics;
using System.Threading;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// <see cref="IMediaSessionBridge"/> sobre el plugin: <c>PlaybackService</c> (ForegroundService de
/// tipo <c>mediaPlayback</c>) + <c>MediaSessionCompat</c> + notificación MediaStyle con carátula,
/// botones y barra de progreso; AVRCP/auriculares; AudioFocus con ducking.
/// Los comandos entrantes los publica <see cref="AndroidPluginBridge"/>.
/// <para>1.0.7: las actualizaciones llegaban a la vez desde el hilo de audio, el pool (carátulas) y el hilo
/// principal, sin orden: una carátula o un estado viejos podían pisar a los nuevos y la notificación quedaba
/// desfasada tras bloquear y desbloquear. Ahora se guardan como «último valor» y las envía un único hilo,
/// en orden y sin bloquear al que llama. Ese hilo además compara cada 2 s la posición que muestra el sistema
/// con la del motor y la corrige si se ha desviado.</para>
/// </summary>
public sealed class AndroidMediaSessionBridge : IMediaSessionBridge
{
    private const int CheckIntervalMs = 2000;
    private const double DriftToleranceSeconds = 0.75;

    private readonly AndroidPluginBridge _plugin;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;
    private volatile bool _running = true;

    // ---- Pendiente de enviar (protegido por _gate) ----
    private bool _activateRequested;
    private bool _deactivateRequested;
    private bool _resyncRequested;
    private bool _metadataDirty;
    private Track? _track;
    private byte[] _artwork = [];
    private bool _stateDirty;
    private PlaybackState _state = PlaybackState.Stopped;
    private double _positionSeconds;
    private float _speed;
    private float _playingSpeed = 1f;
    private long _stateStamp;

    // ---- Solo hilo de envío ----
    private bool _serviceStarted;
    private bool _keepAlive;
    private PlaybackState _sentState = PlaybackState.Stopped;
    private double _sentPosition;
    private float _sentSpeed;
    private long _sentStamp;

    public AndroidMediaSessionBridge(AndroidPluginBridge plugin)
    {
        _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
        _worker = new Thread(Run)
        {
            IsBackground = true,
            Name = "MonshouNoMusic.MediaSession",
        };
        _worker.Start();
    }

    public bool IsAvailable => true;

    /// <summary>
    /// Estado real del motor, para corregir la barra del sistema si se desvía (pausas del driver de audio al
    /// bloquear la pantalla, retrasos al entregar las actualizaciones). Lo asigna el arranque de la app.
    /// </summary>
    public Func<PlaybackSnapshot>? SnapshotProvider { get; set; }

    public void Activate()
    {
        lock (_gate)
        {
            _activateRequested = true;
            _deactivateRequested = false;
        }

        _wake.Set();
    }

    public void Deactivate()
    {
        lock (_gate)
        {
            _deactivateRequested = true;
            _activateRequested = false;
        }

        _wake.Set();
    }

    public void UpdateNowPlaying(Track track, ReadOnlySpan<byte> artworkPng)
    {
        ArgumentNullException.ThrowIfNull(track);
        lock (_gate)
        {
            bool sameTrack = _track is not null && _track.Id == track.Id;
            if (!artworkPng.IsEmpty)
            {
                if (!sameTrack)
                {
                    return; // carátula de una pista que ya no suena
                }

                _artwork = artworkPng.ToArray();
            }
            else if (!sameTrack)
            {
                _artwork = [];
            }

            _track = track;
            _metadataDirty = true;
        }

        _wake.Set();
    }

    public void UpdatePlaybackState(PlaybackState state, double positionSeconds, double durationSeconds, float speed)
    {
        lock (_gate)
        {
            _state = state;
            _positionSeconds = double.IsFinite(positionSeconds) ? Math.Max(0, positionSeconds) : 0;
            _speed = speed;
            if (state == PlaybackState.Playing && speed > 0f)
            {
                _playingSpeed = speed; // velocidad elegida por el usuario (0,5×–2×), para las correcciones de deriva
            }

            _stateStamp = Stopwatch.GetTimestamp();
            _stateDirty = true;
            if (state is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Buffering or PlaybackState.Loading)
            {
                _activateRequested = true;
                _deactivateRequested = false;
            }
        }

        _ = durationSeconds;
        _wake.Set();
    }

    /// <summary>Vuelve a enviar pista, carátula y posición actuales (al volver a la app o desbloquear).</summary>
    public void Resync()
    {
        lock (_gate)
        {
            _resyncRequested = true;
        }

        _wake.Set();
    }

    public bool RequestAudioFocus() => _plugin.RequestAudioFocus();

    public void AbandonAudioFocus() => _plugin.AbandonAudioFocus();

    public void Poll()
    {
        // Las señales del plugin llegan por el hilo de Godot sin necesidad de sondeo.
    }

    public void Dispose()
    {
        if (!_running)
        {
            return;
        }

        Deactivate();
        _running = false;
        _wake.Set();
        _worker.Join(1000);
    }

    // ------------------------------------------------------------ Hilo de envío

    private void Run()
    {
        while (true)
        {
            _wake.WaitOne(CheckIntervalMs);
            bool running = _running;
            try
            {
                Flush();
            }
            catch (Exception ex)
            {
                Logger.Exception(LogCategory.Platform, ex, "MediaSession");
            }

            if (!running)
            {
                return;
            }
        }
    }

    private void Flush()
    {
        bool activate, deactivate, resync, metadataDirty, stateDirty;
        Track? track;
        byte[] artwork;
        PlaybackState state;
        double position;
        float speed;
        float playingSpeed;
        long stamp;
        lock (_gate)
        {
            activate = _activateRequested;
            deactivate = _deactivateRequested;
            resync = _resyncRequested;
            metadataDirty = _metadataDirty || resync;
            stateDirty = _stateDirty;
            track = _track;
            artwork = _artwork;
            state = _state;
            position = _positionSeconds;
            speed = _speed;
            playingSpeed = _playingSpeed;
            stamp = _stateStamp;
            _activateRequested = false;
            _deactivateRequested = false;
            _resyncRequested = false;
            _metadataDirty = false;
            _stateDirty = false;
        }

        if (deactivate)
        {
            SetKeepAlive(false);
            if (_serviceStarted)
            {
                _plugin.StopPlaybackService();
                _serviceStarted = false;
            }

            _sentState = PlaybackState.Stopped;
            return;
        }

        if (metadataDirty && track is not null)
        {
            long durationMs = (long)track.Audio.Duration.TotalMilliseconds;
            string artist = track.Metadata.Artist.Length > 0 ? track.Metadata.Artist : track.Metadata.EffectiveAlbumArtist;
            _plugin.UpdateMetadata(track.DisplayTitle, artist, track.Metadata.Album, durationMs, artwork);
        }

        if (activate && state is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Buffering or PlaybackState.Loading)
        {
            // El plugin responde al momento si el servicio ya existe. Se vuelve a pedir en cada caso porque el
            // sistema puede haberlo destruido (app quitada de recientes en pausa) sin que lo sepamos.
            _serviceStarted = _plugin.StartPlaybackService() || _serviceStarted;
        }

        if (stateDirty)
        {
            // La actualización pudo esperar en la cola: se suma lo que ya ha sonado desde que se tomó.
            if (state == PlaybackState.Playing)
            {
                position += Stopwatch.GetElapsedTime(stamp).TotalSeconds * speed;
            }

            SendState(state, position, speed);
            return;
        }

        if ((resync || _sentState == PlaybackState.Playing) && SnapshotProvider is { } provider)
        {
            PlaybackSnapshot snapshot = provider();
            if (snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused))
            {
                return;
            }

            double shown = _sentPosition + (_sentState == PlaybackState.Playing ? Stopwatch.GetElapsedTime(_sentStamp).TotalSeconds * _sentSpeed : 0);
            if (resync || snapshot.State != _sentState || Math.Abs(shown - snapshot.PositionSeconds) > DriftToleranceSeconds)
            {
                float realSpeed = snapshot.State == PlaybackState.Playing ? playingSpeed : 0f;
                SendState(snapshot.State, snapshot.PositionSeconds, realSpeed);
            }
        }
    }

    private void SendState(PlaybackState state, double positionSeconds, float speed)
    {
        SetKeepAlive(state is PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Loading);
        long positionMs = (long)(Math.Max(0, positionSeconds) * 1000.0);
        _plugin.UpdatePlaybackState((int)state, positionMs, speed);
        _sentState = state;
        _sentPosition = Math.Max(0, positionSeconds);
        _sentSpeed = speed;
        _sentStamp = Stopwatch.GetTimestamp();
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
}
