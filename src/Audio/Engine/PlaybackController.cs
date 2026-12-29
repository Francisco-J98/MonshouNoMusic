using System;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;

namespace MonshouNoMusic.Audio.Engine;

/// <summary>
/// Orquesta cola + motor + biblioteca + sesión multimedia. Funciona igual en primer y segundo
/// plano: recibe notificaciones del hilo de bombeo y comandos multimedia (notificación Android,
/// auriculares/Bluetooth, teclas multimedia, bandeja) y resuelve pistas en el pool de hilos.
/// </summary>
public sealed class PlaybackController :
    IPlaybackController,
    IAudioEngineListener,
    IEventListener<MediaCommandEvent>,
    IEventListener<AudioFocusChangedEvent>,
    IDisposable
{
    private const double RestartThresholdSeconds = 3.0;
    private const float DuckFactor = 0.2f;
    private const int MaxConsecutiveFailures = 10;

    private readonly IAudioEngine _engine;
    private readonly IPlaybackQueue _queue;
    private readonly ILibraryRepository _library;
    private readonly IMediaSessionBridge? _session;
    private readonly AppEventHub _events;
    private readonly CancellationTokenSource _cts = new();
    private readonly ObservedQueue _observedQueue;
    private Track? _currentTrack;

    // Siguiente pista pedida al motor para enlazarla sin huecos (-1: el motor aún no la ha pedido).
    private long _preparedNextId = NotRequested;
    private const long NotRequested = -1;
    private int _consecutiveFailures;
    private bool _resumeOnFocusGain;
    private int _generation;

    // ---- Velocidad y pistas largas (1.1.0) ----
    private volatile float _speed = 1f;
    private volatile bool _resumeLongTracks = true;

    // ---- Temporizador de apagado (1.1.0) ----
    private const double SleepFadeSeconds = 6.0;
    private const int SleepFadeStepMilliseconds = 200;
    private const int SleepRestoreDelayMilliseconds = 1500;
    private readonly Lock _sleepGate = new();
    private readonly Timer _sleepTimer;
    private SleepTimerMode _sleepMode;
    private long _sleepDeadline;
    private bool _sleepFading;
    private bool _sleepRestorePending;
    private volatile bool _stopAfterCurrent;

    public PlaybackController(IAudioEngine engine, IPlaybackQueue queue, ILibraryRepository library, IMediaSessionBridge? session, AppEventHub events)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _session = session;
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _observedQueue = new ObservedQueue(_queue, this);
        _sleepTimer = new Timer(static state => ((PlaybackController)state!).OnSleepTick(), this, Timeout.Infinite, Timeout.Infinite);
        _engine.SetListener(this);
        _events.MediaCommands.Subscribe(this);
        _events.AudioFocus.Subscribe(this);
    }

    /// <summary>
    /// Cola de reproducción. Los cambios hechos a través de esta propiedad (aleatorio, repetición, reordenar,
    /// quitar, «reproducir a continuación») vuelven a preparar la siguiente pista del motor si ya no coincide.
    /// </summary>
    public IPlaybackQueue Queue => _observedQueue;

    /// <summary>
    /// Se invoca en un hilo del pool cada vez que empieza una pista, también con la app en segundo plano
    /// (donde el bucle principal de Godot está parado). La interfaz lo usa para guardar la sesión.
    /// </summary>
    public Action? TrackStartedInBackground { get; set; }

    public Track? CurrentTrack => Volatile.Read(ref _currentTrack);

    /// <summary>Velocidad de reproducción vigente (la que se comunica a la notificación y al Bluetooth).</summary>
    public float PlaybackSpeed => _speed;

    /// <summary>
    /// Ajustes de audio que afectan al controlador: velocidad (para que la barra de la notificación avance al
    /// ritmo real) y si se recuerda la posición de las pistas largas. El motor recibe los suyos aparte.
    /// </summary>
    public void ApplyAudioSettings(AudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _resumeLongTracks = settings.ResumeLongTracks;
        float speed = AudioSettings.ClampSpeed(settings.PlaybackSpeed);
        if (speed == _speed)
        {
            return;
        }

        _speed = speed;
        if (_session is not null && _engine.State == PlaybackState.Playing)
        {
            PlaybackSnapshot s = _engine.Snapshot;
            _session.UpdatePlaybackState(PlaybackState.Playing, s.PositionSeconds, s.DurationSeconds, speed);
        }
    }

    // ------------------------------------------------------------ Temporizador de apagado

    /// <summary>Estado del temporizador de apagado. Consultable cada frame (sin asignaciones).</summary>
    public SleepTimerStatus SleepTimer
    {
        get
        {
            lock (_sleepGate)
            {
                return _sleepMode switch
                {
                    SleepTimerMode.Timed => new SleepTimerStatus(SleepTimerMode.Timed, TimeSpan.FromSeconds(Math.Max(0, SecondsUntil(_sleepDeadline)))),
                    SleepTimerMode.EndOfTrack => new SleepTimerStatus(SleepTimerMode.EndOfTrack, TimeSpan.Zero),
                    _ => SleepTimerStatus.Off,
                };
            }
        }
    }

    private static double SecondsUntil(long deadline) =>
        (deadline - System.Diagnostics.Stopwatch.GetTimestamp()) / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>
    /// Pausa la música pasado <paramref name="duration"/>, bajando el volumen en los últimos segundos. Usa un
    /// temporizador del sistema y no el bucle de Godot, que en Android se detiene con la app en segundo plano.
    /// </summary>
    public void StartSleepTimer(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            CancelSleepTimer();
            return;
        }

        bool wasEndOfTrack;
        lock (_sleepGate)
        {
            wasEndOfTrack = _sleepMode == SleepTimerMode.EndOfTrack;
            RestoreSleepVolumeLocked();
            _sleepMode = SleepTimerMode.Timed;
            _sleepDeadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(duration.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
            ScheduleSleepLocked(duration.TotalSeconds);
        }

        if (wasEndOfTrack)
        {
            ReleaseStopAfterCurrent();
        }
    }

    /// <summary>Deja terminar la canción que suena y no empieza la siguiente.</summary>
    public void SleepAtEndOfTrack()
    {
        lock (_sleepGate)
        {
            RestoreSleepVolumeLocked();
            _sleepMode = SleepTimerMode.EndOfTrack;
            _sleepTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        _stopAfterCurrent = true;
        if (Interlocked.Read(ref _preparedNextId) != NotRequested)
        {
            // El motor ya tenía enlazada la siguiente: se retira para que no arranque sola.
            Interlocked.Exchange(ref _preparedNextId, 0);
            _engine.PrepareNext(null);
        }
    }

    public void CancelSleepTimer()
    {
        bool wasEndOfTrack;
        lock (_sleepGate)
        {
            wasEndOfTrack = _sleepMode == SleepTimerMode.EndOfTrack;
            _sleepMode = SleepTimerMode.Off;
            RestoreSleepVolumeLocked();
            _sleepTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (wasEndOfTrack)
        {
            ReleaseStopAfterCurrent();
        }
    }

    private void ReleaseStopAfterCurrent()
    {
        _stopAfterCurrent = false;
        if (Interlocked.Read(ref _preparedNextId) != NotRequested)
        {
            // El motor pidió la siguiente mientras estaba retenida y no volverá a pedirla: se enlaza ahora.
            PrepareNextFromQueue();
        }
    }

    /// <summary>Programa el siguiente aviso: al empezar el fundido final, o ya dentro de él.</summary>
    private void ScheduleSleepLocked(double remainingSeconds)
    {
        double wait = remainingSeconds > SleepFadeSeconds ? remainingSeconds - SleepFadeSeconds : Math.Min(remainingSeconds, SleepFadeStepMilliseconds / 1000.0);
        _sleepTimer.Change(Math.Max(1, (int)Math.Min(int.MaxValue - 1, wait * 1000.0)), Timeout.Infinite);
    }

    private void RestoreSleepVolumeLocked()
    {
        if (_sleepFading || _sleepRestorePending)
        {
            _sleepFading = false;
            _sleepRestorePending = false;
            _engine.SetDuckingFactor(1f);
        }
    }

    private void OnSleepTick()
    {
        bool pause = false;
        try
        {
            lock (_sleepGate)
            {
                if (_sleepRestorePending)
                {
                    // La pausa ya hizo su fundido: el volumen vuelve a su sitio para la próxima vez.
                    _sleepRestorePending = false;
                    _engine.SetDuckingFactor(1f);
                    return;
                }

                if (_sleepMode != SleepTimerMode.Timed)
                {
                    return;
                }

                double remaining = SecondsUntil(_sleepDeadline);
                if (remaining > SleepFadeSeconds + 0.05)
                {
                    ScheduleSleepLocked(remaining);
                    return;
                }

                if (remaining > 0)
                {
                    _sleepFading = true;
                    _engine.SetDuckingFactor((float)Math.Clamp(remaining / SleepFadeSeconds, 0.03, 1.0));
                    ScheduleSleepLocked(remaining);
                    return;
                }

                _sleepMode = SleepTimerMode.Off;
                _sleepFading = false;
                _sleepRestorePending = true;
                _sleepTimer.Change(SleepRestoreDelayMilliseconds, Timeout.Infinite);
                pause = true;
            }

            if (pause)
            {
                Logger.Info(LogCategory.Audio, "Temporizador de apagado: reproducción en pausa.");
                Pause();
            }
        }
        catch (ObjectDisposedException)
        {
            // Apagado de la app con el temporizador en marcha.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Audio, ex, "Temporizador de apagado");
        }
    }

    // ------------------------------------------------------------ Posición de pistas largas

    /// <summary>
    /// Guarda por dónde va la pista actual si es larga (audiolibro, sesión). Se llama al pausar, parar, cambiar
    /// de pista y al guardar la sesión; es barato y no bloquea.
    /// </summary>
    public void RememberPosition()
    {
        Track? track = Volatile.Read(ref _currentTrack);
        if (track is null || !_resumeLongTracks)
        {
            return;
        }

        PlaybackSnapshot s = _engine.Snapshot;
        if (s.CurrentTrack != track.Id || s.DurationSeconds < AudioSettings.LongTrackSeconds)
        {
            return;
        }

        _ = StoreResumeSafeAsync(track.Id, ResumePoint(s.PositionSeconds, s.DurationSeconds));
    }

    /// <summary>
    /// Posición que merece guardarse, o <c>null</c> si la pista está al principio o prácticamente acabada
    /// (en ese caso la próxima vez empieza desde cero).
    /// </summary>
    internal static double? ResumePoint(double positionSeconds, double durationSeconds)
    {
        const double Margin = 30.0;
        return positionSeconds > Margin && positionSeconds < durationSeconds - Margin ? positionSeconds : null;
    }

    private void ForgetPosition(Track? track)
    {
        if (track is not null && track.Audio.Duration.TotalSeconds >= AudioSettings.LongTrackSeconds)
        {
            _ = StoreResumeSafeAsync(track.Id, null);
        }
    }

    private async Task StoreResumeSafeAsync(TrackId id, double? seconds)
    {
        try
        {
            await _library.SetResumePositionAsync(id, seconds, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Apagado.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Database, ex, "Posición de pista larga");
        }
    }

    /// <summary>
    /// Fase 3: lector de carátulas para la notificación / pantalla de bloqueo. La imagen se extrae en
    /// un hilo de fondo y se envía solo si la pista sigue siendo la actual.
    /// </summary>
    public Core.Contracts.Metadata.IMetadataReader? ArtworkReader { get; set; }

    private void PushArtwork(Track track)
    {
        Result<ArtworkData> art = ArtworkReader!.ReadArtwork(track.Location.FilePath, CancellationToken.None);
        if (!art.IsSuccess)
        {
            return;
        }

        try
        {
            if (ReferenceEquals(Volatile.Read(ref _currentTrack), track))
            {
                _session?.UpdateNowPlaying(track, art.Value.Bytes);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(art.Value.Buffer);
        }
    }

    /// <summary>Sustituye la cola y empieza a reproducir.</summary>
    public void PlayQueue(ReadOnlySpan<TrackId> tracks, int startIndex)
    {
        _queue.SetQueue(tracks, startIndex);
        _consecutiveFailures = 0;
        PublishQueue();
        PlayCurrentFromQueue(0);
    }

    /// <summary>Fase 4: salta a una posición de la cola actual y la reproduce (vista de cola).</summary>
    public void PlayAt(int queueIndex)
    {
        if (_queue.JumpTo(queueIndex))
        {
            _consecutiveFailures = 0;
            PublishQueue();
            PlayCurrentFromQueue(0);
        }
    }

    public void TogglePlayPause()
    {
        switch (_engine.State)
        {
            case PlaybackState.Playing:
            case PlaybackState.Loading:
                Pause();
                break;
            case PlaybackState.Paused:
                Resume();
                break;
            default:
                PlayCurrentFromQueue(0);
                break;
        }
    }

    public void Pause()
    {
        _resumeOnFocusGain = false;
        RememberPosition();
        _engine.Pause();
    }

    public void Resume()
    {
        if (_session is not null && !_session.RequestAudioFocus())
        {
            Logger.Info(LogCategory.Audio, "Foco de audio denegado (llamada en curso).");
            return;
        }

        _engine.Resume();
    }

    public void Next()
    {
        if (_queue.MoveNext(userInitiated: true))
        {
            PublishQueue();
            PlayCurrentFromQueue(0);
        }
    }

    public void Previous()
    {
        if (_engine.Snapshot.PositionSeconds > RestartThresholdSeconds)
        {
            _engine.Seek(0);
            return;
        }

        if (_queue.MovePrevious())
        {
            PublishQueue();
            PlayCurrentFromQueue(0);
        }
        else
        {
            _engine.Seek(0);
        }
    }

    public void Seek(double seconds)
    {
        _engine.Seek(seconds);

        // La sesión del sistema (notificación, pantalla de bloqueo, Bluetooth) extrapola la barra desde la
        // última posición publicada. Un salto no cambia el estado, así que antes nadie la actualizaba y la
        // barra volvía al punto anterior: se publica la posición de destino en el acto.
        PlaybackState state = _engine.State;
        if (_session is not null && state is PlaybackState.Playing or PlaybackState.Paused)
        {
            PlaybackSnapshot snap = _engine.Snapshot;
            double target = snap.DurationSeconds > 0 ? Math.Clamp(seconds, 0, snap.DurationSeconds) : Math.Max(0, seconds);
            _session.UpdatePlaybackState(state, target, snap.DurationSeconds, state == PlaybackState.Playing ? _speed : 0f);
        }
    }

    public void Stop()
    {
        RememberPosition();
        _engine.Stop();
        _session?.AbandonAudioFocus();
    }

    // ------------------------------------------------------------ IAudioEngineListener (hilo de bombeo)

    public void OnTrackStarted(Track track, bool automaticTransition)
    {
        _consecutiveFailures = 0;
        Interlocked.Exchange(ref _preparedNextId, NotRequested);
        if (automaticTransition)
        {
            // Normalmente la pista enlazada es la siguiente de la cola. Si la cola cambió en el último instante
            // (aleatorio, reordenar) y ya no lo es, se apunta la cola a lo que realmente suena cuando está en
            // ella, en vez de dejar la interfaz señalando otra canción.
            if (_queue.PeekNext() == track.Id || !_queue.JumpToTrack(track.Id))
            {
                _queue.MoveNext(userInitiated: false);
            }

            PublishQueue();

            // La anterior sonó hasta el final: si era larga, la próxima vez empieza desde el principio.
            ForgetPosition(Volatile.Read(ref _currentTrack));
        }

        Volatile.Write(ref _currentTrack, track);
        _session?.UpdateNowPlaying(track, ReadOnlySpan<byte>.Empty);
        if (_session is not null && ArtworkReader is not null && track.Artwork.IsValid)
        {
            _ = Task.Run(() => PushArtwork(track));
        }

        PlaybackSnapshot s = _engine.Snapshot;
        _session?.UpdatePlaybackState(PlaybackState.Playing, 0, track.Audio.Duration.TotalSeconds > 0 ? track.Audio.Duration.TotalSeconds : s.DurationSeconds, _speed);
        IncrementPlayCount(track);
        if (TrackStartedInBackground is { } checkpoint)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    checkpoint();
                }
                catch (Exception ex)
                {
                    Logger.Exception(LogCategory.Audio, ex, "Guardado de sesión al cambiar de pista");
                }
            });
        }
    }

    public void OnQueueEnded(Track lastTrack)
    {
        ForgetPosition(lastTrack);
        Interlocked.Exchange(ref _preparedNextId, NotRequested);
        if (_stopAfterCurrent)
        {
            // Temporizador «al terminar la canción»: la cola queda apuntando a la siguiente, sin reproducirla,
            // para que al pulsar Reproducir se continúe por donde tocaba.
            _stopAfterCurrent = false;
            lock (_sleepGate)
            {
                if (_sleepMode == SleepTimerMode.EndOfTrack)
                {
                    _sleepMode = SleepTimerMode.Off;
                }
            }

            if (_queue.MoveNext(userInitiated: false))
            {
                PublishQueue();
            }

            Logger.Info(LogCategory.Audio, "Temporizador de apagado: fin de la canción.");
            _session?.UpdatePlaybackState(PlaybackState.Stopped, 0, 0, 0f);
            return;
        }


        // El motor se quedó sin pista enlazada. Si la cola aún tiene siguiente es que no llegó a tiempo
        // (almacenamiento lento, salto cerca del final) o que su fichero falló: antes la reproducción se
        // detenía sin avisar; ahora se continúa con ella (y si falla, OnTrackFailed salta a la que sigue).
        if (_queue.PeekNext().IsValid && _consecutiveFailures < MaxConsecutiveFailures && _queue.MoveNext(userInitiated: false))
        {
            PublishQueue();
            PlayCurrentFromQueue(0);
            return;
        }

        _session?.UpdatePlaybackState(PlaybackState.Stopped, 0, 0, 0f);
    }

    public void OnNextTrackRequested(Track current)
    {
        _ = current;
        PrepareNextFromQueue();
    }

    private void PrepareNextFromQueue()
    {
        TrackId nextId = _stopAfterCurrent ? TrackId.None : _queue.PeekNext();
        Interlocked.Exchange(ref _preparedNextId, nextId.IsValid ? nextId.Value : 0);
        if (!nextId.IsValid)
        {
            _engine.PrepareNext(null);
            return;
        }

        int generation = Volatile.Read(ref _generation);
        _ = ResolveAsync(nextId, generation, static (self, track, _) =>
        {
            // Solo si sigue siendo la siguiente: la cola pudo cambiar mientras se leía de la base de datos.
            if (Interlocked.Read(ref self._preparedNextId) == track.Id.Value)
            {
                self._engine.PrepareNext(track);
            }
        }, 0, resume: false);
    }

    /// <summary>La cola cambió desde fuera: si el motor ya tenía enlazada otra «siguiente», se sustituye.</summary>
    private void OnQueueMutated()
    {
        long prepared = Interlocked.Read(ref _preparedNextId);
        if (prepared == NotRequested || _stopAfterCurrent)
        {
            return; // el motor aún no ha pedido la siguiente: la pedirá con la cola ya actualizada
        }

        TrackId next = _queue.PeekNext();
        if ((next.IsValid ? next.Value : 0) != prepared)
        {
            PrepareNextFromQueue();
        }
    }

    public void OnStateChanged(PlaybackState previous, PlaybackState current, ErrorCode error)
    {
        // La instantánea del motor aún es la del ciclo anterior: al cargar otra pista contenía la posición de
        // la que sonaba antes y la barra de la notificación saltaba a ese punto.
        PlaybackSnapshot s = _engine.Snapshot;
        double position = current == PlaybackState.Loading ? 0 : s.PositionSeconds;
        _session?.UpdatePlaybackState(current, position, s.DurationSeconds, current == PlaybackState.Playing ? _speed : 0f);
        if (current == PlaybackState.Playing)
        {
            _session?.Activate();
        }

        _ = previous;
        _ = error;
    }

    public void OnTrackFailed(Track track, ErrorCode error)
    {
        Logger.Log(LogLevel.Warning, LogCategory.Audio, $"Pista omitida ({error}): {track.Location.FilePath}");
        if (++_consecutiveFailures >= MaxConsecutiveFailures)
        {
            Logger.Error(LogCategory.Audio, "Demasiados fallos consecutivos; reproducción detenida.");
            _engine.Stop();
            return;
        }

        // Si falló la pista actual, saltar a la siguiente.
        if (_queue.Current == track.Id && _queue.MoveNext(userInitiated: true))
        {
            PublishQueue();
            PlayCurrentFromQueue(0);
        }
    }

    // ------------------------------------------------------------ Eventos (hilo principal)

    public void OnEvent(in MediaCommandEvent e)
    {
        // Al registro: «Copiar diagnóstico» muestra así si la pausa la pidió el Bluetooth, la notificación…
        Logger.Log(LogLevel.Info, LogCategory.Audio, $"Orden externa: {CommandName(e.Command)} ({SourceName(e.Source)}).");
        switch (e.Command)
        {
            case MediaCommand.Play:
                if (_engine.State == PlaybackState.Paused)
                {
                    Resume();
                }
                else if (_engine.State != PlaybackState.Playing)
                {
                    PlayCurrentFromQueue(0);
                }

                break;
            case MediaCommand.Pause:
                Pause();
                break;
            case MediaCommand.TogglePlayPause:
                TogglePlayPause();
                break;
            case MediaCommand.Stop:
                Stop();
                break;
            case MediaCommand.Next:
                Next();
                break;
            case MediaCommand.Previous:
                Previous();
                break;
            case MediaCommand.SeekTo:
                Seek(e.ArgumentSeconds);
                break;
            case MediaCommand.SeekRelative:
                Seek(Math.Max(0, _engine.Snapshot.PositionSeconds + e.ArgumentSeconds));
                break;
            case MediaCommand.ToggleShuffle:
                _observedQueue.Shuffle = _queue.Shuffle == ShuffleMode.On ? ShuffleMode.Off : ShuffleMode.On;
                PublishQueue();
                break;
            case MediaCommand.CycleRepeat:
                _observedQueue.Repeat = _queue.Repeat switch
                {
                    RepeatMode.Off => RepeatMode.All,
                    RepeatMode.All => RepeatMode.One,
                    _ => RepeatMode.Off,
                };
                break;
            case MediaCommand.VolumeUp:
                _engine.Volume = Math.Min(1f, _engine.Volume + 0.05f);
                break;
            case MediaCommand.VolumeDown:
                _engine.Volume = Math.Max(0f, _engine.Volume - 0.05f);
                break;
            case MediaCommand.Mute:
                _engine.IsMuted = !_engine.IsMuted;
                break;
        }
    }

    public void OnEvent(in AudioFocusChangedEvent e)
    {
        switch (e.Change)
        {
            case AudioFocusChange.Gained:
                Logger.Info(LogCategory.Audio, "Foco de audio recuperado.");
                _engine.SetDuckingFactor(1f);
                if (_resumeOnFocusGain)
                {
                    _resumeOnFocusGain = false;
                    if (_engine.State == PlaybackState.Stopped)
                    {
                        // La interrupción llegó mientras se cargaba la pista: no había nada que reanudar.
                        PlayCurrentFromQueue(0);
                    }
                    else
                    {
                        _engine.Resume();
                    }
                }

                break;
            case AudioFocusChange.LostTransientCanDuck:
                _engine.SetDuckingFactor(DuckFactor);
                break;
            case AudioFocusChange.LostTransient:
                Logger.Info(LogCategory.Audio, "Foco de audio cedido un momento a otra app.");
                if (_engine.State is PlaybackState.Playing or PlaybackState.Loading)
                {
                    // También mientras carga: antes la pista empezaba a sonar encima de la llamada.
                    _resumeOnFocusGain = true;
                    RememberPosition();
                    _engine.Pause();
                }

                break;
            case AudioFocusChange.LostPermanent:
            case AudioFocusChange.BecomingNoisy:
                Logger.Info(LogCategory.Audio, e.Change == AudioFocusChange.BecomingNoisy
                    ? "Pausa: se desconectaron los auriculares o el altavoz."
                    : "Pausa: otra app se quedó con el audio.");
                _resumeOnFocusGain = false;
                RememberPosition();
                _engine.Pause();
                break;
        }
    }

    private static string CommandName(MediaCommand command) => command switch
    {
        MediaCommand.Play => "reproducir",
        MediaCommand.Pause => "pausa",
        MediaCommand.TogglePlayPause => "reproducir/pausa",
        MediaCommand.Stop => "detener",
        MediaCommand.Next => "siguiente",
        MediaCommand.Previous => "anterior",
        MediaCommand.SeekTo or MediaCommand.SeekRelative => "saltar",
        _ => "otra",
    };

    private static string SourceName(MediaCommandSource source) => source switch
    {
        MediaCommandSource.AndroidMediaSession => "notificación, reloj o Bluetooth",
        MediaCommandSource.HeadsetOrBluetooth => "botón de auriculares o Bluetooth",
        MediaCommandSource.DesktopMediaKey => "tecla multimedia",
        MediaCommandSource.SystemTray => "bandeja del sistema",
        _ => "app",
    };

    public void Dispose()
    {
        _events.MediaCommands.Unsubscribe(this);
        _events.AudioFocus.Unsubscribe(this);
        _engine.SetListener(null);
        _sleepTimer.Dispose();
        _cts.Cancel();
        _cts.Dispose();
    }

    // ------------------------------------------------------------ Internos

    private void PlayCurrentFromQueue(double startSeconds)
    {
        TrackId id = _queue.Current;
        if (!id.IsValid)
        {
            return;
        }

        if (_session is not null && !_session.RequestAudioFocus())
        {
            Logger.Info(LogCategory.Audio, "Foco de audio denegado; no se inicia la reproducción.");
            return;
        }

        RememberPosition(); // la pista que se deja a medias
        int generation = Interlocked.Increment(ref _generation);
        Interlocked.Exchange(ref _preparedNextId, NotRequested);
        _ = ResolveAsync(id, generation, static (self, track, start) => self._engine.Play(track, start), startSeconds, resume: startSeconds <= 0);
    }

    private async Task ResolveAsync(TrackId id, int generation, Action<PlaybackController, Track, double> onResolved, double startSeconds, bool resume)
    {
        try
        {
            Track? track = await _library.GetTrackAsync(id, _cts.Token).ConfigureAwait(false);
            if (generation != Volatile.Read(ref _generation))
            {
                return; // superado por otra petición
            }

            if (track is null)
            {
                Logger.Log(LogLevel.Warning, LogCategory.Audio, $"La pista {id.Value} ya no existe en la biblioteca.");
                if (_queue.Current == id && ++_consecutiveFailures < MaxConsecutiveFailures && _queue.MoveNext(userInitiated: true))
                {
                    // Pista borrada de la biblioteca pero aún en la cola (o en la sesión guardada): antes el
                    // botón de reproducir no hacía nada; ahora se pasa a la siguiente.
                    PublishQueue();
                    PlayCurrentFromQueue(0);
                }

                return;
            }

            if (resume && _resumeLongTracks && track.Audio.Duration.TotalSeconds >= AudioSettings.LongTrackSeconds)
            {
                // Pista larga dejada a medias: se retoma donde iba.
                double? saved = await _library.GetResumePositionAsync(id, _cts.Token).ConfigureAwait(false);
                if (generation != Volatile.Read(ref _generation))
                {
                    return;
                }

                if (saved is { } point && ResumePoint(point, track.Audio.Duration.TotalSeconds) is { } start)
                {
                    startSeconds = start;
                }
            }

            onResolved(this, track, startSeconds);
        }
        catch (OperationCanceledException)
        {
            // Apagado.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Audio, ex, "Resolución de pista");
        }
    }

    private void IncrementPlayCount(Track track)
    {
        // Incremento atómico en la base de datos: la copia de la pista que tiene el motor se resolvió hasta
        // 30 s antes (pista enlazada) y guardar sus estadísticas encima borraba un favorito marcado después.
        _ = RecordPlaySafeAsync(track.Id, DateTime.UtcNow);
    }

    private async Task RecordPlaySafeAsync(TrackId id, DateTime playedUtc)
    {
        try
        {
            await _library.RecordPlayAsync(id, playedUtc, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Apagado.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Database, ex, "Estadísticas de reproducción");
        }
    }

    private void PublishQueue() => _events.DeferredQueueChanged.Enqueue(new QueueChangedEvent(_queue.Count, _queue.CurrentIndex));

    /// <summary>Vista de la cola que avisa al controlador de cada cambio hecho desde fuera.</summary>
    private sealed class ObservedQueue(IPlaybackQueue inner, PlaybackController owner) : IPlaybackQueue
    {
        public int Count => inner.Count;

        public int CurrentIndex => inner.CurrentIndex;

        public RepeatMode Repeat
        {
            get => inner.Repeat;
            set
            {
                inner.Repeat = value;
                owner.OnQueueMutated();
            }
        }

        public ShuffleMode Shuffle
        {
            get => inner.Shuffle;
            set
            {
                inner.Shuffle = value;
                owner.OnQueueMutated();
            }
        }

        public TrackId Current => inner.Current;

        public void SetQueue(ReadOnlySpan<TrackId> tracks, int startIndex)
        {
            inner.SetQueue(tracks, startIndex);
            owner.OnQueueMutated();
        }

        public void Enqueue(ReadOnlySpan<TrackId> tracks)
        {
            inner.Enqueue(tracks);
            owner.OnQueueMutated();
        }

        public void EnqueueNext(ReadOnlySpan<TrackId> tracks)
        {
            inner.EnqueueNext(tracks);
            owner.OnQueueMutated();
        }

        public void RemoveAt(int index)
        {
            inner.RemoveAt(index);
            owner.OnQueueMutated();
        }

        public void Move(int fromIndex, int toIndex)
        {
            inner.Move(fromIndex, toIndex);
            owner.OnQueueMutated();
        }

        public void Clear()
        {
            inner.Clear();
            owner.OnQueueMutated();
        }

        public TrackId PeekNext() => inner.PeekNext();

        public bool MoveNext(bool userInitiated) => inner.MoveNext(userInitiated);

        public bool MovePrevious() => inner.MovePrevious();

        public bool JumpTo(int index) => inner.JumpTo(index);

        public bool JumpToTrack(TrackId id) => inner.JumpToTrack(id);

        public int CopyTo(Span<TrackId> destination, int offset) => inner.CopyTo(destination, offset);
    }
}
