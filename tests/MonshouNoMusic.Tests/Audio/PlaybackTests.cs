using MonshouNoMusic.Audio.Engine;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Audio;

public class PlaybackQueueTests
{
    private static TrackId[] Ids(int n) => Enumerable.Range(1, n).Select(i => new TrackId(i)).ToArray();

    private static TrackId[] Snapshot(PlaybackQueue q)
    {
        var buf = new TrackId[q.Count];
        q.CopyTo(buf, 0);
        return buf;
    }

    [Fact]
    public void LinearNavigationAndRepeatModes()
    {
        var q = new PlaybackQueue();
        q.SetQueue(Ids(3), 0);
        Assert.Equal(new TrackId(1), q.Current);
        Assert.Equal(new TrackId(2), q.PeekNext());
        Assert.True(q.MoveNext(false));
        Assert.True(q.MoveNext(false));
        Assert.False(q.MoveNext(false)); // fin sin repetición
        Assert.Equal(TrackId.None, q.PeekNext());
        q.Repeat = RepeatMode.All;
        Assert.True(q.MoveNext(false));
        Assert.Equal(new TrackId(1), q.Current);
        Assert.True(q.MovePrevious());
        Assert.Equal(new TrackId(3), q.Current);
        q.Repeat = RepeatMode.One;
        Assert.Equal(new TrackId(3), q.PeekNext()); // automático repite
        Assert.True(q.MoveNext(userInitiated: true)); // el usuario sí avanza
        Assert.NotEqual(new TrackId(3), q.Current);
    }

    [Fact]
    public void Shuffle_IsPermutation_KeepsCurrent_AndRestoresOrder()
    {
        var q = new PlaybackQueue();
        q.SetQueue(Ids(200), 50);
        q.Shuffle = ShuffleMode.On;
        Assert.Equal(new TrackId(51), q.Current);
        TrackId[] shuffled = Snapshot(q);
        Assert.Equal(Ids(200).OrderBy(i => i.Value), shuffled.OrderBy(i => i.Value));
        Assert.NotEqual(Ids(200), shuffled);
        q.Shuffle = ShuffleMode.Off;
        Assert.Equal(Ids(200), Snapshot(q));
        Assert.Equal(new TrackId(51), q.Current);
    }

    [Fact]
    public void EnqueueNext_InsertsAfterCurrent_InBothModes()
    {
        foreach (ShuffleMode mode in new[] { ShuffleMode.Off, ShuffleMode.On })
        {
            var q = new PlaybackQueue();
            q.SetQueue(Ids(10), 3);
            q.Shuffle = mode;
            TrackId current = q.Current;
            q.EnqueueNext([new TrackId(100), new TrackId(101)]);
            Assert.Equal(current, q.Current);
            Assert.True(q.MoveNext(false));
            Assert.Equal(new TrackId(100), q.Current);
            Assert.True(q.MoveNext(false));
            Assert.Equal(new TrackId(101), q.Current);
            Assert.Equal(12, q.Count);
        }
    }

    [Fact]
    public void MoveRemoveJumpAndBounds()
    {
        var q = new PlaybackQueue();
        q.SetQueue(Ids(5), 2); // actual = 3
        q.Move(0, 4);           // [2,3,4,5,1]
        Assert.Equal(new TrackId(3), q.Current);
        Assert.Equal(1, q.CurrentIndex);
        q.RemoveAt(0);          // [3,4,5,1]
        Assert.Equal(0, q.CurrentIndex);
        Assert.Equal(new TrackId(3), q.Current);
        q.RemoveAt(99);
        q.Move(-1, 2);
        Assert.Equal(4, q.Count);
        Assert.False(q.JumpTo(4));
        Assert.True(q.JumpTo(3));
        Assert.Equal(new TrackId(1), q.Current);
        q.RemoveAt(3);           // quitar la actual (última)
        Assert.Equal(new TrackId(5), q.Current);
        q.Clear();
        Assert.Equal(TrackId.None, q.Current);
        Assert.False(q.MoveNext(true));
        Assert.False(q.MovePrevious());
    }

    [Fact]
    public void Enqueue_AppendsAndSetQueueClamps()
    {
        var q = new PlaybackQueue();
        q.SetQueue(Ids(3), 99);
        Assert.Equal(new TrackId(3), q.Current);
        q.Enqueue([new TrackId(9)]);
        Assert.Equal(new TrackId(9), Snapshot(q)[^1]);
        q.SetQueue([], 0);
        Assert.Equal(-1, q.CurrentIndex);
    }

    [Fact]
    public void ConcurrentAccess_IsSafe()
    {
        var q = new PlaybackQueue();
        q.SetQueue(Ids(1000), 0);
        q.Repeat = RepeatMode.All;
        Parallel.Invoke(
            () => { for (int i = 0; i < 20_000; i++) { q.MoveNext(false); } },
            () => { for (int i = 0; i < 2_000; i++) { q.Shuffle = (ShuffleMode)(i & 1); } },
            () => { for (int i = 0; i < 2_000; i++) { q.Enqueue([new TrackId(5000 + i)]); } },
            () => { Span<TrackId> b = stackalloc TrackId[64]; for (int i = 0; i < 5_000; i++) { q.CopyTo(b, i % 900); _ = q.PeekNext(); } });
        Assert.Equal(3000, q.Count);
        Assert.True(q.Current.IsValid);
    }
}

public sealed class FakeEngine : IAudioEngine
{
    public readonly List<string> Calls = [];
    private IAudioEngineListener? _listener;

    public PlaybackState State { get; set; } = PlaybackState.Stopped;

    public double Position { get; set; }

    public TrackId CurrentId { get; set; } = TrackId.None;
    public double Duration { get; set; }
    public double LastStart { get; private set; } = -1;
    public PlaybackSnapshot Snapshot => PlaybackSnapshot.Idle with { State = State, PositionSeconds = Position, CurrentTrack = CurrentId, DurationSeconds = Duration };

    public float Volume { get; set; } = 1f;

    public bool IsMuted { get; set; }

    public float Ducking { get; private set; } = 1f;

    public TaskCompletionSource<Track> Played { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ResetPlayed() => Played = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);

    public Result Play(Track track, double startSeconds = 0)
    {
        lock (Calls)
        {
            Calls.Add("play:" + track.Id.Value);
        }

        State = PlaybackState.Playing;
        CurrentId = track.Id;
        Duration = track.Audio.Duration.TotalSeconds;
        Position = startSeconds;
        LastStart = startSeconds;
        Played.TrySetResult(track);
        return Result.Ok;
    }

    public Result PrepareNext(Track? next)
    {
        lock (Calls)
        {
            Calls.Add("next:" + (next?.Id.Value ?? 0));
        }

        return Result.Ok;
    }

    public void Pause()
    {
        Calls.Add("pause");
        State = PlaybackState.Paused;
    }

    public void Resume()
    {
        Calls.Add("resume");
        State = PlaybackState.Playing;
    }

    public void Stop()
    {
        Calls.Add("stop");
        State = PlaybackState.Stopped;
    }

    public Result Seek(double seconds)
    {
        Calls.Add("seek:" + seconds);
        Position = seconds;
        return Result.Ok;
    }

    public void ApplySettings(AudioSettings settings)
    {
    }

    public void SetDuckingFactor(float factor) => Ducking = factor;

    public void SetListener(IAudioEngineListener? listener) => _listener = listener;

    public void Tick(double deltaSeconds)
    {
    }

    public IAudioEngineListener Listener => _listener!;

    public void Dispose()
    {
    }
}

public sealed class PlaybackControllerTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private SqliteLibraryRepository _repo = null!;
    private TrackId[] _ids = [];

    public async Task InitializeAsync()
    {
        _repo = new SqliteLibraryRepository(_dir.File("lib.db"));
        await _repo.InitializeAsync(default);
        await _repo.UpsertTracksAsync(Enumerable.Range(0, 5).Select(i => TrackFactory.Make(i)).ToList(), default);
        _ids = new TrackId[5];
        await _repo.QueryTrackIdsAsync(TrackQuery.All with { SortBy = TrackField.Title }, 0, _ids, default);
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        _dir.Dispose();
    }

    private static async Task<Track> WaitPlay(FakeEngine e) => await e.Played.Task.WaitAsync(TimeSpan.FromSeconds(15));

    [Fact]
    public async Task PlayQueue_ResolvesTrackFromLibrary()
    {
        var engine = new FakeEngine();
        var hub = new AppEventHub();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, hub);
        ctl.PlayQueue(_ids, 2);
        Track t = await WaitPlay(engine);
        Assert.Equal(_ids[2], t.Id);
        Assert.True(hub.DispatchDeferred() > 0); // QueueChanged publicado
    }

    [Fact]
    public async Task Previous_RestartsAfterThreeSeconds_ElseGoesBack()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 2);
        await WaitPlay(engine);
        engine.Position = 10;
        engine.ResetPlayed();
        ctl.Previous();
        Assert.Contains("seek:0", engine.Calls);
        engine.Position = 1;
        ctl.Previous();
        Assert.Equal(_ids[1], (await WaitPlay(engine)).Id);
    }

    [Fact]
    public async Task MediaCommandsAndAudioFocus()
    {
        var engine = new FakeEngine();
        var hub = new AppEventHub();
        var queue = new PlaybackQueue();
        using var ctl = new PlaybackController(engine, queue, _repo, null, hub);
        ctl.PlayQueue(_ids, 0);
        await WaitPlay(engine);

        hub.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.LostTransientCanDuck));
        Assert.Equal(0.2f, engine.Ducking);
        hub.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.LostTransient));
        Assert.Equal(PlaybackState.Paused, engine.State);
        hub.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.Gained));
        Assert.Equal(PlaybackState.Playing, engine.State);
        Assert.Equal(1f, engine.Ducking);
        hub.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.BecomingNoisy)); // auriculares desconectados
        Assert.Equal(PlaybackState.Paused, engine.State);
        hub.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.Gained));
        Assert.Equal(PlaybackState.Paused, engine.State); // no se reanuda solo tras "noisy"

        hub.MediaCommands.Publish(new MediaCommandEvent(MediaCommand.ToggleShuffle, MediaCommandSource.UserInterface, 0));
        Assert.Equal(ShuffleMode.On, queue.Shuffle);
        hub.MediaCommands.Publish(new MediaCommandEvent(MediaCommand.CycleRepeat, MediaCommandSource.UserInterface, 0));
        Assert.Equal(RepeatMode.All, queue.Repeat);
        hub.MediaCommands.Publish(new MediaCommandEvent(MediaCommand.VolumeDown, MediaCommandSource.UserInterface, 0));
        Assert.Equal(0.95f, engine.Volume, 3);
        hub.MediaCommands.Publish(new MediaCommandEvent(MediaCommand.SeekRelative, MediaCommandSource.UserInterface, -30));
        Assert.Equal(0, engine.Position);
        hub.MediaCommands.Publish(new MediaCommandEvent(MediaCommand.Mute, MediaCommandSource.UserInterface, 0));
        Assert.True(engine.IsMuted);
    }

    [Fact]
    public async Task FailedTracks_SkipAndStopAfterTooMany()
    {
        var engine = new FakeEngine();
        var queue = new PlaybackQueue();
        using var ctl = new PlaybackController(engine, queue, _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track first = await WaitPlay(engine);
        engine.ResetPlayed();
        engine.Listener.OnTrackFailed(first, ErrorCode.CorruptFile);
        Assert.Equal(_ids[1], (await WaitPlay(engine)).Id);

        queue.Repeat = RepeatMode.All;
        for (int i = 0; i < 12; i++)
        {
            engine.Listener.OnTrackFailed(new Track { Id = new TrackId(-1), Location = StorageLocation.FromPath("/x"), Metadata = TrackMetadata.Empty }, ErrorCode.CorruptFile);
        }

        Assert.Contains("stop", engine.Calls);
    }

    [Fact]
    public async Task GaplessPreparation_AndPlayCountStats()
    {
        var engine = new FakeEngine();
        var queue = new PlaybackQueue();
        using var ctl = new PlaybackController(engine, queue, _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track first = await WaitPlay(engine);
        engine.Listener.OnTrackStarted(first, automaticTransition: false);
        engine.Listener.OnNextTrackRequested(first);
        for (int i = 0; i < 500 && !engine.Calls.Contains("next:" + _ids[1].Value); i++)
        {
            await Task.Delay(20);
        }

        Assert.Contains("next:" + _ids[1].Value, engine.Calls);
        Track? stored = null;
        for (int i = 0; i < 500 && (stored?.Stats.PlayCount ?? 0) == 0; i++)
        {
            await Task.Delay(20);
            stored = await _repo.GetTrackAsync(first.Id, default);
        }

        Assert.Equal(1, stored!.Stats.PlayCount);
        Assert.NotNull(stored.Stats.LastPlayedUtc);

        // Transición automática gapless: la cola avanza sin pedir otra reproducción.
        engine.Listener.OnTrackStarted((await _repo.GetTrackAsync(_ids[1], default))!, automaticTransition: true);
        Assert.Equal(_ids[1], queue.Current);
    }

    private static async Task WaitCall(FakeEngine engine, string call)
    {
        for (int i = 0; i < 750; i++)
        {
            lock (engine.Calls)
            {
                if (engine.Calls.Contains(call))
                {
                    return;
                }
            }

            await Task.Delay(20);
        }

        Assert.Fail("El motor no recibió " + call);
    }

    /// <summary>1.0.8: cambiar la cola con la siguiente pista ya enlazada vuelve a enlazar la correcta.</summary>
    [Fact]
    public async Task QueueChange_RePreparesTheLinkedNextTrack()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track first = await WaitPlay(engine);
        engine.Listener.OnTrackStarted(first, automaticTransition: false);

        // Antes de que el motor pida la siguiente, cambiar la cola no prepara nada.
        ctl.Queue.Move(4, 1);
        ctl.Queue.Move(1, 4);
        lock (engine.Calls)
        {
            Assert.DoesNotContain(engine.Calls, c => c.StartsWith("next:", StringComparison.Ordinal));
        }

        engine.Listener.OnNextTrackRequested(first);
        await WaitCall(engine, "next:" + _ids[1].Value);

        // «Reproducir a continuación» otra pista: la enlazada pasa a ser esa.
        ctl.Queue.EnqueueNext([_ids[4]]);
        await WaitCall(engine, "next:" + _ids[4].Value);

        // Repetir una: la siguiente es la propia pista.
        ctl.Queue.Repeat = RepeatMode.One;
        await WaitCall(engine, "next:" + first.Id.Value);

        // Sin cambios reales no se vuelve a preparar.
        int before;
        lock (engine.Calls)
        {
            before = engine.Calls.Count;
        }

        ctl.Queue.Repeat = RepeatMode.One;
        await Task.Delay(150);
        lock (engine.Calls)
        {
            Assert.Equal(before, engine.Calls.Count);
        }
    }

    /// <summary>1.0.8: si la pista enlazada ya no es la siguiente de la cola, la cola sigue a lo que suena.</summary>
    [Fact]
    public async Task AutomaticTransition_FollowsTheTrackThatActuallyPlays()
    {
        var engine = new FakeEngine();
        var queue = new PlaybackQueue();
        using var ctl = new PlaybackController(engine, queue, _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        await WaitPlay(engine);
        Track third = (await _repo.GetTrackAsync(_ids[3], default))!;
        engine.Listener.OnTrackStarted(third, automaticTransition: true);
        Assert.Equal(_ids[3], queue.Current);
        Assert.Equal(3, queue.CurrentIndex);
    }

    /// <summary>1.0.8: el motor se quedó sin siguiente pero la cola aún tiene: se continúa en vez de parar.</summary>
    [Fact]
    public async Task QueueEndedWithTracksLeft_ContinuesWithTheNextOne()
    {
        var engine = new FakeEngine();
        var queue = new PlaybackQueue();
        using var ctl = new PlaybackController(engine, queue, _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 3);
        Track t = await WaitPlay(engine);
        engine.ResetPlayed();
        engine.Listener.OnQueueEnded(t);
        Assert.Equal(_ids[4], (await WaitPlay(engine)).Id);

        // Última pista y sin repetición: ahí sí termina.
        engine.ResetPlayed();
        engine.Listener.OnQueueEnded(t);
        await Task.Delay(200);
        Assert.False(engine.Played.Task.IsCompleted);
        Assert.Equal(_ids[4], queue.Current);
    }

    /// <summary>1.0.8: una pista de la cola que ya no está en la biblioteca se salta en vez de no hacer nada.</summary>
    [Fact]
    public async Task MissingTrackInQueue_IsSkipped()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue([new TrackId(987_654), _ids[2]], 0);
        Assert.Equal(_ids[2], (await WaitPlay(engine)).Id);
    }

    /// <summary>1.0.8: contar una reproducción no pisa un favorito marcado después de cargar la pista.</summary>
    [Fact]
    public async Task PlayCount_DoesNotOverwriteFavorite()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track stale = await WaitPlay(engine); // copia con IsFavorite = false
        Assert.True((await _repo.SetFavoriteAsync(stale.Id, true, default)).IsSuccess);
        engine.Listener.OnTrackStarted(stale, automaticTransition: false);
        Track? stored = null;
        for (int i = 0; i < 500 && (stored?.Stats.PlayCount ?? 0) == 0; i++)
        {
            await Task.Delay(20);
            stored = await _repo.GetTrackAsync(stale.Id, default);
        }

        Assert.Equal(1, stored!.Stats.PlayCount);
        Assert.True(stored.Stats.IsFavorite);

        Assert.True((await _repo.SetFavoriteAsync(stale.Id, false, default)).IsSuccess);
        stored = await _repo.GetTrackAsync(stale.Id, default);
        Assert.False(stored!.Stats.IsFavorite);
        Assert.Equal(1, stored.Stats.PlayCount);
    }

    /// <summary>1.0.8: aviso de pista iniciada en segundo plano (guardado de sesión con la app oculta).</summary>
    [Fact]
    public async Task TrackStarted_RaisesBackgroundCheckpoint()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ctl.TrackStartedInBackground = () => called.TrySetResult();
        ctl.PlayQueue(_ids, 0);
        engine.Listener.OnTrackStarted(await WaitPlay(engine), automaticTransition: false);
        await called.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void JumpToTrack_PrefersTheNextOccurrence()
    {
        var q = new PlaybackQueue();
        q.SetQueue([new TrackId(1), new TrackId(2), new TrackId(1), new TrackId(3)], 0);
        Assert.True(q.JumpToTrack(new TrackId(1)));
        Assert.Equal(2, q.CurrentIndex);
        Assert.True(q.JumpToTrack(new TrackId(1)));
        Assert.Equal(0, q.CurrentIndex);
        Assert.False(q.JumpToTrack(new TrackId(99)));
        Assert.False(new PlaybackQueue().JumpToTrack(new TrackId(1)));
    }
}
