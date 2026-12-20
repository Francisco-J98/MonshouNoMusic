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
    private Track? _currentTrack;
    private int _consecutiveFailures;
    private bool _resumeOnFocusGain;
    private int _generation;

    public PlaybackController(IAudioEngine engine, IPlaybackQueue queue, ILibraryRepository library, IMediaSessionBridge? session, AppEventHub events)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _session = session;
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _engine.SetListener(this);
        _events.MediaCommands.Subscribe(this);
        _events.AudioFocus.Subscribe(this);
    }

    public IPlaybackQueue Queue => _queue;

    public Track? CurrentTrack => Volatile.Read(ref _currentTrack);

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
            _session.UpdatePlaybackState(state, target, snap.DurationSeconds, state == PlaybackState.Playing ? 1f : 0f);
        }
    }

    public void Stop()
    {
        _engine.Stop();
        _session?.AbandonAudioFocus();
    }

    // ------------------------------------------------------------ IAudioEngineListener (hilo de bombeo)

    public void OnTrackStarted(Track track, bool automaticTransition)
    {
        _consecutiveFailures = 0;
        if (automaticTransition)
        {
            _queue.MoveNext(userInitiated: false);
            PublishQueue();
        }

        Volatile.Write(ref _currentTrack, track);
        _session?.UpdateNowPlaying(track, ReadOnlySpan<byte>.Empty);
        if (_session is not null && ArtworkReader is not null && track.Artwork.IsValid)
        {
            _ = Task.Run(() => PushArtwork(track));
        }

        PlaybackSnapshot s = _engine.Snapshot;
        _session?.UpdatePlaybackState(PlaybackState.Playing, 0, track.Audio.Duration.TotalSeconds > 0 ? track.Audio.Duration.TotalSeconds : s.DurationSeconds, 1f);
        IncrementPlayCount(track);
    }

    public void OnQueueEnded(Track lastTrack)
    {
        // Cola terminada (sin repetición): se deja preparada la primera pista.
        _session?.UpdatePlaybackState(PlaybackState.Stopped, 0, 0, 0f);
        _ = lastTrack;
    }

    public void OnNextTrackRequested(Track current)
    {
        TrackId nextId = _queue.PeekNext();
        if (!nextId.IsValid)
        {
            _engine.PrepareNext(null);
            return;
        }

        int generation = Volatile.Read(ref _generation);
        _ = ResolveAsync(nextId, generation, static (self, track, _) => self._engine.PrepareNext(track), 0);
        _ = current;
    }

    public void OnStateChanged(PlaybackState previous, PlaybackState current, ErrorCode error)
    {
        // La instantánea del motor aún es la del ciclo anterior: al cargar otra pista contenía la posición de
        // la que sonaba antes y la barra de la notificación saltaba a ese punto.
        PlaybackSnapshot s = _engine.Snapshot;
        double position = current == PlaybackState.Loading ? 0 : s.PositionSeconds;
        _session?.UpdatePlaybackState(current, position, s.DurationSeconds, current == PlaybackState.Playing ? 1f : 0f);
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
                _queue.Shuffle = _queue.Shuffle == ShuffleMode.On ? ShuffleMode.Off : ShuffleMode.On;
                PublishQueue();
                break;
            case MediaCommand.CycleRepeat:
                _queue.Repeat = _queue.Repeat switch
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
                _engine.SetDuckingFactor(1f);
                if (_resumeOnFocusGain)
                {
                    _resumeOnFocusGain = false;
                    _engine.Resume();
                }

                break;
            case AudioFocusChange.LostTransientCanDuck:
                _engine.SetDuckingFactor(DuckFactor);
                break;
            case AudioFocusChange.LostTransient:
                if (_engine.State == PlaybackState.Playing)
                {
                    _resumeOnFocusGain = true;
                    _engine.Pause();
                }

                break;
            case AudioFocusChange.LostPermanent:
            case AudioFocusChange.BecomingNoisy:
                _resumeOnFocusGain = false;
                _engine.Pause();
                break;
        }
    }

    public void Dispose()
    {
        _events.MediaCommands.Unsubscribe(this);
        _events.AudioFocus.Unsubscribe(this);
        _engine.SetListener(null);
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

        int generation = Interlocked.Increment(ref _generation);
        _ = ResolveAsync(id, generation, static (self, track, start) => self._engine.Play(track, start), startSeconds);
    }

    private async Task ResolveAsync(TrackId id, int generation, Action<PlaybackController, Track, double> onResolved, double startSeconds)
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
                return;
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
        TrackStats stats = track.Stats with { PlayCount = track.Stats.PlayCount + 1, LastPlayedUtc = DateTime.UtcNow };
        _ = UpdateStatsSafeAsync(track.Id, stats);
    }

    private async Task UpdateStatsSafeAsync(TrackId id, TrackStats stats)
    {
        try
        {
            await _library.UpdateStatsAsync(id, stats, _cts.Token).ConfigureAwait(false);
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
}
