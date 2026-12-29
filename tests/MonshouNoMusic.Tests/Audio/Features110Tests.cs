using Microsoft.Data.Sqlite;
using MonshouNoMusic.Audio.Engine;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Platform.Abstractions;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.Storage.Settings;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Audio;

/// <summary>Sesión multimedia de pega: recuerda el último estado publicado.</summary>
public sealed class FakeSession : IMediaSessionBridge
{
    public volatile float LastSpeed = -1f;
    public PlaybackState LastState;

    public bool IsAvailable => true;

    public void Activate()
    {
    }

    public void Deactivate()
    {
    }

    public void UpdateNowPlaying(Track track, ReadOnlySpan<byte> artworkPng)
    {
    }

    public void UpdatePlaybackState(PlaybackState state, double positionSeconds, double durationSeconds, float speed)
    {
        LastState = state;
        LastSpeed = speed;
    }

    public bool RequestAudioFocus() => true;

    public void AbandonAudioFocus()
    {
    }

    public void Poll()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>1.1.0: temporizador de apagado, velocidad y posición de pistas largas en el controlador.</summary>
public sealed class PlaybackFeatures110Tests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private SqliteLibraryRepository _repo = null!;
    private TrackId[] _ids = [];
    private TrackId _longId;

    public async Task InitializeAsync()
    {
        _repo = new SqliteLibraryRepository(_dir.File("lib.db"));
        await _repo.InitializeAsync(default);
        var tracks = Enumerable.Range(0, 4).Select(i => TrackFactory.Make(i)).ToList();
        tracks.Add(TrackFactory.Make(900, path: "/audiolibros/libro.mp3", seconds: 3600));
        await _repo.UpsertTracksAsync(tracks, default);
        _ids = new TrackId[5];
        await _repo.QueryTrackIdsAsync(TrackQuery.All with { SortBy = TrackField.Duration }, 0, _ids, default);
        _longId = _ids[4];
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        _dir.Dispose();
    }

    private static async Task<Track> WaitPlay(FakeEngine e) => await e.Played.Task.WaitAsync(TimeSpan.FromSeconds(15));

    private static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("No ocurrió: " + what);
    }

    private static bool HasCall(FakeEngine engine, string call)
    {
        lock (engine.Calls)
        {
            return engine.Calls.Contains(call);
        }
    }

    [Fact]
    public async Task SleepTimer_PausesWhenTimeIsUp_AndRestoresVolume()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        await WaitPlay(engine);
        Assert.False(ctl.SleepTimer.IsActive);

        ctl.StartSleepTimer(TimeSpan.FromMilliseconds(600));
        SleepTimerStatus status = ctl.SleepTimer;
        Assert.Equal(SleepTimerMode.Timed, status.Mode);
        Assert.InRange(status.Remaining.TotalSeconds, 0.0, 0.6);

        // Dentro del fundido final el volumen baja antes de pausar.
        await WaitUntil(() => engine.Ducking < 1f || engine.State == PlaybackState.Paused, "fundido del temporizador");
        await WaitUntil(() => engine.State == PlaybackState.Paused, "pausa del temporizador");
        Assert.False(ctl.SleepTimer.IsActive);

        // Tras la pausa el volumen vuelve a su sitio: la próxima reproducción no empieza atenuada.
        await WaitUntil(() => engine.Ducking == 1f, "volumen restaurado");
    }

    [Fact]
    public async Task SleepTimer_CancelDuringFade_RestoresVolumeAndKeepsPlaying()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        await WaitPlay(engine);

        ctl.StartSleepTimer(TimeSpan.FromSeconds(3)); // menos que el fundido: empieza a bajar enseguida
        await WaitUntil(() => engine.Ducking < 1f, "fundido del temporizador");
        ctl.CancelSleepTimer();
        Assert.Equal(1f, engine.Ducking);
        Assert.False(ctl.SleepTimer.IsActive);
        await Task.Delay(400);
        Assert.Equal(PlaybackState.Playing, engine.State);
        Assert.Equal(1f, engine.Ducking);

        ctl.StartSleepTimer(TimeSpan.Zero); // duración no válida = desactivar
        Assert.False(ctl.SleepTimer.IsActive);
    }

    [Fact]
    public async Task SleepAtEndOfTrack_DoesNotStartTheNextOne_AndLeavesQueueReady()
    {
        var engine = new FakeEngine();
        var queue = new PlaybackQueue();
        using var ctl = new PlaybackController(engine, queue, _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track first = await WaitPlay(engine);
        engine.Listener.OnTrackStarted(first, automaticTransition: false);

        // El motor ya tenía enlazada la siguiente: al activar el modo se retira.
        engine.Listener.OnNextTrackRequested(first);
        await WaitUntil(() => HasCall(engine, "next:" + _ids[1].Value), "siguiente enlazada");
        ctl.SleepAtEndOfTrack();
        Assert.Equal(SleepTimerMode.EndOfTrack, ctl.SleepTimer.Mode);
        Assert.True(HasCall(engine, "next:0"));

        // Cambiar la cola no vuelve a enlazar nada mientras el modo está activo.
        int before;
        lock (engine.Calls)
        {
            before = engine.Calls.Count;
        }

        ctl.Queue.EnqueueNext([_ids[3]]);
        await Task.Delay(150);
        lock (engine.Calls)
        {
            Assert.Equal(before, engine.Calls.Count);
        }

        // Termina la canción: no se reproduce otra, la cola apunta a la siguiente y el modo se apaga.
        engine.ResetPlayed();
        engine.State = PlaybackState.Stopped;
        engine.Listener.OnQueueEnded(first);
        await Task.Delay(200);
        Assert.False(engine.Played.Task.IsCompleted);
        Assert.Equal(1, queue.CurrentIndex);
        Assert.False(ctl.SleepTimer.IsActive);

        // Al pulsar Reproducir continúa por donde tocaba.
        ctl.TogglePlayPause();
        Assert.Equal(_ids[3], (await WaitPlay(engine)).Id);
    }

    [Fact]
    public async Task SleepAtEndOfTrack_Cancelled_LinksTheNextTrackAgain()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track first = await WaitPlay(engine);
        engine.Listener.OnTrackStarted(first, automaticTransition: false);

        ctl.SleepAtEndOfTrack();
        engine.Listener.OnNextTrackRequested(first); // el motor la pide con el modo activo: no se enlaza
        Assert.True(HasCall(engine, "next:0"));
        Assert.False(HasCall(engine, "next:" + _ids[1].Value));

        ctl.CancelSleepTimer();
        await WaitUntil(() => HasCall(engine, "next:" + _ids[1].Value), "siguiente enlazada al cancelar");
    }

    [Fact]
    public async Task AudioFocus_TransientLoss_PausesAndResumes_AlsoWhileLoading()
    {
        var engine = new FakeEngine();
        var events = new AppEventHub();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, new FakeSession(), events);
        ctl.PlayQueue(_ids, 0);
        Track first = await WaitPlay(engine);

        events.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.LostTransient));
        Assert.Equal(PlaybackState.Paused, engine.State);
        events.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.Gained));
        Assert.True(HasCall(engine, "resume"));

        // Interrupción mientras se carga la pista: el motor cancela la carga y queda parado.
        engine.State = PlaybackState.Loading;
        events.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.LostTransient));
        Assert.Equal(PlaybackState.Paused, engine.State); // se pidió la pausa
        engine.State = PlaybackState.Stopped;
        engine.ResetPlayed();
        events.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.Gained));
        Assert.Equal(first.Id, (await WaitPlay(engine)).Id);

        // Al desconectar los auriculares se pausa y no vuelve sola.
        engine.Calls.Clear();
        events.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.BecomingNoisy));
        events.AudioFocus.Publish(new AudioFocusChangedEvent(AudioFocusChange.Gained));
        Assert.True(HasCall(engine, "pause"));
        Assert.False(HasCall(engine, "resume"));
    }

    [Fact]
    public async Task PlaybackSpeed_IsReportedToTheMediaSession()
    {
        var engine = new FakeEngine();
        var session = new FakeSession();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, session, new AppEventHub());
        Assert.Equal(1f, ctl.PlaybackSpeed);
        ctl.PlayQueue(_ids, 0);
        Track t = await WaitPlay(engine);
        engine.Listener.OnTrackStarted(t, automaticTransition: false);
        Assert.Equal(1f, session.LastSpeed);

        ctl.ApplyAudioSettings(new AudioSettings { PlaybackSpeed = 1.5f });
        Assert.Equal(1.5f, ctl.PlaybackSpeed);
        Assert.Equal(1.5f, session.LastSpeed); // la barra de la notificación avanza al ritmo real

        engine.Listener.OnStateChanged(PlaybackState.Playing, PlaybackState.Paused, MonshouNoMusic.Core.Results.ErrorCode.None);
        Assert.Equal(0f, session.LastSpeed);
        engine.Listener.OnStateChanged(PlaybackState.Paused, PlaybackState.Playing, MonshouNoMusic.Core.Results.ErrorCode.None);
        Assert.Equal(1.5f, session.LastSpeed);

        ctl.ApplyAudioSettings(new AudioSettings { PlaybackSpeed = 99f }); // fuera de rango: se limita
        Assert.Equal(AudioSettings.MaxPlaybackSpeed, ctl.PlaybackSpeed);
        Assert.Equal(1f, AudioSettings.ClampSpeed(float.NaN));
        Assert.Equal(AudioSettings.MinPlaybackSpeed, AudioSettings.ClampSpeed(0f));
    }

    [Fact]
    public async Task LongTrack_ResumesWhereItWasLeft_AndForgetsWhenFinished()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 4);
        Track book = await WaitPlay(engine);
        Assert.Equal(_longId, book.Id);
        Assert.Equal(0, engine.LastStart);
        engine.Listener.OnTrackStarted(book, automaticTransition: false);

        // Se deja a medias (minuto 20) al pasar a otra canción.
        engine.Position = 1200;
        engine.ResetPlayed();
        ctl.PlayAt(0);
        await WaitPlay(engine);
        await WaitUntil(() => _repo.GetResumePositionAsync(_longId, default).AsTask().GetAwaiter().GetResult() is { } p && Math.Abs(p - 1200) < 0.01, "posición guardada");

        // Al volver, empieza donde iba.
        engine.ResetPlayed();
        ctl.PlayAt(4);
        await WaitPlay(engine);
        Assert.Equal(1200, engine.LastStart, 2);
        engine.Listener.OnTrackStarted(book, automaticTransition: false);

        // Con la opción desactivada empieza desde el principio (y no se guarda nada nuevo).
        ctl.ApplyAudioSettings(new AudioSettings { ResumeLongTracks = false });
        engine.Position = 2000;
        ctl.Pause();
        engine.ResetPlayed();
        ctl.PlayAt(4);
        await WaitPlay(engine);
        Assert.Equal(0, engine.LastStart);
        Assert.Equal(1200, (await _repo.GetResumePositionAsync(_longId, default))!.Value, 2);

        // Si suena hasta el final, se olvida.
        ctl.ApplyAudioSettings(new AudioSettings { ResumeLongTracks = true });
        engine.Listener.OnTrackStarted(book, automaticTransition: false);
        engine.State = PlaybackState.Stopped;
        engine.Listener.OnQueueEnded(book);
        await WaitUntil(() => _repo.GetResumePositionAsync(_longId, default).AsTask().GetAwaiter().GetResult() is null, "posición olvidada");
    }

    [Fact]
    public async Task ShortTracks_NeverStoreAResumePosition()
    {
        var engine = new FakeEngine();
        using var ctl = new PlaybackController(engine, new PlaybackQueue(), _repo, null, new AppEventHub());
        ctl.PlayQueue(_ids, 0);
        Track t = await WaitPlay(engine);
        engine.Listener.OnTrackStarted(t, automaticTransition: false);
        engine.Position = 90;
        ctl.Pause();
        ctl.RememberPosition();
        await Task.Delay(150);
        Assert.Null(await _repo.GetResumePositionAsync(t.Id, default));

        Assert.Null(PlaybackController.ResumePoint(10, 3600));      // casi al principio
        Assert.Null(PlaybackController.ResumePoint(3590, 3600));    // prácticamente acabada
        Assert.Equal(1800, PlaybackController.ResumePoint(1800, 3600));
    }
}

/// <summary>1.1.0: carpetas, historial y estadísticas en SQLite; ajustes nuevos.</summary>
public sealed class LibraryFeatures110Tests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private SqliteLibraryRepository _repo = null!;

    public async Task InitializeAsync()
    {
        _repo = new SqliteLibraryRepository(_dir.File("lib.db"));
        await _repo.InitializeAsync(default);
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        _dir.Dispose();
    }

    private async Task<TrackId> IdOf(string path) => (await _repo.FindByPathAsync(path, default))!.Id;

    [Fact]
    public async Task Folders_GroupTracksByTheirDirectory()
    {
        await _repo.UpsertTracksAsync(
        [
            TrackFactory.Make(1, path: "/storage/emulated/0/Music/Rock/a.mp3"),
            TrackFactory.Make(2, path: "/storage/emulated/0/Music/Rock/b.mp3"),
            TrackFactory.Make(3, path: "/storage/emulated/0/Music/Rock/Directo/c.mp3"),
            TrackFactory.Make(4, path: "/storage/emulated/0/Music/rock/d.mp3"),       // distinta: mayúsculas
            TrackFactory.Make(5, path: "/storage/ABCD-1234/Música (ñ)/e.flac"),
            TrackFactory.Make(6, path: @"C:\Users\ana\Music\Jazz\f.mp3"),              // rutas de Windows
            TrackFactory.Make(7, path: @"C:\Users\ana\Music\Jazz\g.mp3"),
            TrackFactory.Make(8, path: "/suelta.mp3"),
        ], default);

        IReadOnlyList<LibraryGroup> folders = await _repo.GetGroupsAsync(LibraryGroupKind.Folder, null, default);
        Assert.Equal(6, folders.Count);
        Assert.All(folders, f => Assert.Equal(LibraryGroupKind.Folder, f.Kind));

        LibraryGroup rock = folders.Single(f => f.Path == "/storage/emulated/0/Music/Rock/");
        Assert.Equal("Rock", rock.Name);
        Assert.Equal("/storage/emulated/0/Music", rock.Artist);
        Assert.Equal(2, rock.TrackCount); // sin la subcarpeta «Directo»
        Assert.Equal(TimeSpan.FromSeconds(360), rock.Duration);

        LibraryGroup jazz = folders.Single(f => f.Name == "Jazz");
        Assert.Equal("C:/Users/ana/Music/Jazz/", jazz.Path);
        Assert.Equal(2, jazz.TrackCount);

        Assert.Equal("Música (ñ)", folders.Single(f => f.Path.StartsWith("/storage/ABCD", StringComparison.Ordinal)).Name);
        Assert.Equal("/", folders.Single(f => f.Path == "/").Name);

        // La consulta de cada carpeta devuelve exactamente sus pistas, ordenadas por ruta.
        var buffer = new TrackId[10];
        int n = await _repo.QueryTrackIdsAsync(rock.ToQuery(), 0, buffer, default);
        Assert.Equal(2, n);
        Assert.Equal(await IdOf("/storage/emulated/0/Music/Rock/a.mp3"), buffer[0]);
        Assert.Equal(await IdOf("/storage/emulated/0/Music/Rock/b.mp3"), buffer[1]);
        Assert.Equal(2, await _repo.CountTracksAsync(jazz.ToQuery(), default));
        Assert.Equal(1, await _repo.CountTracksAsync(TrackQuery.All with { DirectoryFilter = "/storage/emulated/0/Music/rock/" }, default));
        Assert.Equal(0, await _repo.CountTracksAsync(TrackQuery.All with { DirectoryFilter = "/no/existe/" }, default));
        Assert.Equal(0, await _repo.CountTracksAsync(TrackQuery.All with { DirectoryFilter = "' OR 1=1 --" }, default));

        // La búsqueda también filtra las carpetas.
        IReadOnlyList<LibraryGroup> found = await _repo.GetGroupsAsync(LibraryGroupKind.Folder, "Título 5", default);
        Assert.Single(found);

        Assert.Equal(("Música", "/a/b"), SqliteLibraryRepository.SplitDirectory("/a/b/Música/"));
        Assert.Equal(("a", "/"), SqliteLibraryRepository.SplitDirectory("/a/"));
        Assert.Equal(("C:", string.Empty), SqliteLibraryRepository.SplitDirectory("C:/"));
        Assert.Equal(("/", string.Empty), SqliteLibraryRepository.SplitDirectory("/"));
    }

    [Fact]
    public async Task ListeningStats_RankByPeriod_AndAllTimeUsesCounters()
    {
        await _repo.UpsertTracksAsync(
        [
            TrackFactory.Make(1, path: "/m/a.mp3", seconds: 100),
            TrackFactory.Make(2, path: "/m/b.mp3", seconds: 200),
            TrackFactory.Make(3, path: "/m/c.mp3", seconds: 300),
        ], default);
        TrackId a = await IdOf("/m/a.mp3");
        TrackId b = await IdOf("/m/b.mp3");
        TrackId c = await IdOf("/m/c.mp3");
        DateTime now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

        await _repo.RecordPlayAsync(a, now.AddDays(-1), default);
        await _repo.RecordPlayAsync(a, now.AddDays(-2), default);
        await _repo.RecordPlayAsync(a, now.AddDays(-20), default);
        await _repo.RecordPlayAsync(b, now.AddDays(-3), default);
        await _repo.RecordPlayAsync(c, now.AddDays(-200), default);
        await _repo.RecordPlayAsync(c, now.AddDays(-400), default);
        await _repo.RecordPlayAsync(new TrackId(99_999), now, default); // pista inexistente: sin historial huérfano

        ListeningStats week = await _repo.GetListeningStatsAsync(StatsPeriod.Week, now, 10, default);
        Assert.Equal(3, week.Plays);
        Assert.Equal(2, week.DistinctTracks);
        Assert.Equal(TimeSpan.FromSeconds(400), week.ListenedTime);
        Assert.Equal(3, week.LibraryTracks);
        Assert.Equal(TimeSpan.FromSeconds(600), week.LibraryDuration);
        Assert.Equal([a, b], week.TopTracks.Select(t => t.Track));
        Assert.Equal(2, week.TopTracks[0].Plays);
        Assert.Equal("Título 1", week.TopTracks[0].Name);
        Assert.Equal(now.AddDays(-400), week.HistorySinceUtc);

        ListeningStats month = await _repo.GetListeningStatsAsync(StatsPeriod.Month, now, 10, default);
        Assert.Equal(4, month.Plays);
        Assert.Equal(3, month.TopTracks[0].Plays);

        ListeningStats year = await _repo.GetListeningStatsAsync(StatsPeriod.Year, now, 10, default);
        Assert.Equal(5, year.Plays);
        Assert.Equal(3, year.DistinctTracks);

        ListeningStats all = await _repo.GetListeningStatsAsync(StatsPeriod.AllTime, now, 2, default);
        Assert.Equal(6, all.Plays);
        Assert.Equal(TimeSpan.FromSeconds(300 + 200 + 600), all.ListenedTime);
        Assert.Equal(2, all.TopTracks.Count); // límite pedido
        Assert.Equal(a, all.TopTracks[0].Track);
        Assert.Equal(3, all.TopArtists.Count == 0 ? 0 : all.TopArtists.Sum(x => x.Plays) >= 5 ? 3 : 0);
        Assert.Equal("Álbum 1", all.TopAlbums[0].Name);
        Assert.Equal("Artista 1", all.TopAlbums[0].Detail);

        // Borrar una pista borra su historial (clave ajena en cascada).
        await _repo.RemoveTracksAsync(new[] { a }, default);
        ListeningStats after = await _repo.GetListeningStatsAsync(StatsPeriod.Month, now, 10, default);
        Assert.Equal(1, after.Plays);

        ListeningStats empty = await _repo.GetListeningStatsAsync(StatsPeriod.Week, now.AddYears(5), 10, default);
        Assert.Equal(0, empty.Plays);
        Assert.Empty(empty.TopTracks);
    }

    [Fact]
    public async Task UpgradeFromVersion1_KeepsDataAndSeedsHistory()
    {
        await _repo.UpsertTracksAsync([TrackFactory.Make(1, path: "/m/a.mp3"), TrackFactory.Make(2, path: "/m/b.mp3")], default);
        TrackId a = await IdOf("/m/a.mp3");
        DateTime played = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        await _repo.RecordPlayAsync(a, played, default);
        await _repo.SetFavoriteAsync(a, true, default);
        await _repo.DisposeAsync();

        // Se deja la base como la creaba la 1.0.x: sin las tablas nuevas y con user_version = 1.
        SqliteConnection.ClearAllPools();
        await using (var conn = new SqliteConnection("Data Source=" + _dir.File("lib.db")))
        {
            await conn.OpenAsync();
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DROP TABLE play_history; DROP TABLE track_resume; PRAGMA user_version=1;";
            await cmd.ExecuteNonQueryAsync();
        }

        SqliteConnection.ClearAllPools();
        _repo = new SqliteLibraryRepository(_dir.File("lib.db"));
        Assert.True((await _repo.InitializeAsync(default)).IsSuccess);

        Track kept = (await _repo.GetTrackAsync(a, default))!;
        Assert.Equal(1, kept.Stats.PlayCount);
        Assert.True(kept.Stats.IsFavorite);

        // El historial nace con la última reproducción conocida, así que el periodo no sale vacío.
        ListeningStats month = await _repo.GetListeningStatsAsync(StatsPeriod.Month, played.AddDays(3), 10, default);
        Assert.Equal(1, month.Plays);
        Assert.Equal(a, month.TopTracks[0].Track);
        Assert.Equal(played, month.HistorySinceUtc);

        // Y las tablas nuevas funcionan.
        Assert.True((await _repo.SetResumePositionAsync(a, 754.5, default)).IsSuccess);
        Assert.Equal(754.5, (await _repo.GetResumePositionAsync(a, default))!.Value, 3);
        Assert.True((await _repo.SetResumePositionAsync(a, 900, default)).IsSuccess); // sobrescribe
        Assert.Equal(900, (await _repo.GetResumePositionAsync(a, default))!.Value, 3);
        Assert.True((await _repo.SetResumePositionAsync(a, null, default)).IsSuccess);
        Assert.Null(await _repo.GetResumePositionAsync(a, default));
        Assert.True((await _repo.SetResumePositionAsync(new TrackId(424242), 10, default)).IsSuccess); // pista inexistente: se ignora
        Assert.Null(await _repo.GetResumePositionAsync(new TrackId(424242), default));
        Assert.True((await _repo.SetResumePositionAsync(a, double.NaN, default)).IsSuccess);
        Assert.Null(await _repo.GetResumePositionAsync(a, default));
    }

    [Fact]
    public async Task Settings_RoundTripNewAudioOptions_AndClampSpeed()
    {
        string directory = _dir.File("config");
        Directory.CreateDirectory(directory);
        var store = new JsonSettingsStore(directory);
        string path = store.FilePath;
        await store.LoadAsync(default);
        Assert.Equal(1f, store.Current.Audio.PlaybackSpeed);
        Assert.True(store.Current.Audio.PreservePitch);
        Assert.True(store.Current.Audio.ResumeLongTracks);

        AppSettings changed = store.Current with
        {
            Audio = store.Current.Audio with { PlaybackSpeed = 1.75f, PreservePitch = false, ResumeLongTracks = false },
        };
        Assert.True((await store.SaveAsync(changed, default)).IsSuccess);

        var reloaded = new JsonSettingsStore(directory);
        await reloaded.LoadAsync(default);
        Assert.Equal(1.75f, reloaded.Current.Audio.PlaybackSpeed);
        Assert.False(reloaded.Current.Audio.PreservePitch);
        Assert.False(reloaded.Current.Audio.ResumeLongTracks);

        // Un valor manipulado en el fichero no llega al motor fuera de rango.
        File.WriteAllText(path, File.ReadAllText(path).Replace("1.75", "250"));
        var tampered = new JsonSettingsStore(directory);
        await tampered.LoadAsync(default);
        Assert.Equal(AudioSettings.MaxPlaybackSpeed, tampered.Current.Audio.PlaybackSpeed);
    }
}

/// <summary>1.1.0: catálogo que ve Android Auto.</summary>
public sealed class MediaBrowseCatalogTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private SqliteLibraryRepository _repo = null!;
    private SqlitePlaylistRepository _playlists = null!;
    private readonly PlaybackQueue _queue = new();
    private MediaBrowseCatalog _catalog = null!;
    private (TrackId[] Ids, int Index, bool Shuffle)? _played;
    private int _queueIndex = -1;
    private int _resumed;

    public async Task InitializeAsync()
    {
        _repo = new SqliteLibraryRepository(_dir.File("lib.db"));
        await _repo.InitializeAsync(default);
        await _repo.UpsertTracksAsync(Enumerable.Range(0, 30).Select(i => TrackFactory.Make(i)).ToList(), default);
        _playlists = new SqlitePlaylistRepository(_repo, null);
        _catalog = new MediaBrowseCatalog(_repo, _playlists, _queue)
        {
            PlayTracks = (ids, index, shuffle) => _played = (ids, index, shuffle),
            PlayQueueIndex = index => _queueIndex = index,
            Resume = () => _resumed++,
        };
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        _dir.Dispose();
    }

    [Fact]
    public async Task Root_ListsSections_AndEveryBrowsableNodeAnswers()
    {
        IReadOnlyList<BrowseItem> root = await _catalog.GetChildrenAsync(MediaBrowseCatalog.Root, default);
        Assert.Equal(7, root.Count);
        Assert.Contains(root, i => i.Id == MediaBrowseCatalog.ShuffleAll && i.Playable && !i.Browsable);
        Assert.All(root, i => Assert.True(i.Browsable ^ i.Playable));
        foreach (BrowseItem item in root.Where(i => i.Browsable))
        {
            _ = await _catalog.GetChildrenAsync(item.Id, default); // ninguna sección lanza con la biblioteca recién creada
        }

        Assert.Empty(await _catalog.GetChildrenAsync("no-existe", default));
        Assert.Empty(await _catalog.GetChildrenAsync("al:###", default));
        Assert.Empty(await _catalog.GetChildrenAsync("pl:abc", default));
    }

    [Fact]
    public async Task Album_Artist_AndPlaylist_PlayTheWholeListFromTheChosenTrack()
    {
        IReadOnlyList<BrowseItem> albums = await _catalog.GetChildrenAsync(MediaBrowseCatalog.Albums, default);
        Assert.Equal(30, albums.Count);
        BrowseItem album = albums.Single(a => a.Title == "Álbum 7");
        Assert.True(album.Browsable);
        Assert.Equal("Artista 7", album.Subtitle);

        IReadOnlyList<BrowseItem> tracks = await _catalog.GetChildrenAsync(album.Id, default);
        BrowseItem only = Assert.Single(tracks);
        Assert.Equal("Título 7", only.Title);
        Assert.True(only.Playable);
        Assert.True(await _catalog.PlayAsync(only.Id, default));
        Assert.NotNull(_played);
        Assert.Equal(0, _played!.Value.Index);
        Assert.False(_played.Value.Shuffle);
        Assert.Equal("Título 7", (await _repo.GetTrackAsync(_played.Value.Ids[0], default))!.Metadata.Title);

        IReadOnlyList<BrowseItem> artists = await _catalog.GetChildrenAsync(MediaBrowseCatalog.Artists, default);
        BrowseItem artist = artists.Single(a => a.Title == "Artista 3");
        Assert.Single(await _catalog.GetChildrenAsync(artist.Id, default));

        // Playlist manual con tres canciones: se reproduce desde la segunda.
        var ids = new TrackId[3];
        await _repo.QueryTrackIdsAsync(TrackQuery.All, 0, ids, default);
        Playlist playlist = (await _playlists.CreateAsync("Coche", PlaylistKind.Manual, null, default)).Value;
        await _playlists.AddTracksAsync(playlist.Id, ids, -1, default);
        IReadOnlyList<BrowseItem> lists = await _catalog.GetChildrenAsync(MediaBrowseCatalog.Playlists, default);
        BrowseItem coche = Assert.Single(lists);
        Assert.Equal("Coche", coche.Title);
        IReadOnlyList<BrowseItem> inside = await _catalog.GetChildrenAsync(coche.Id, default);
        Assert.Equal(3, inside.Count);
        _played = null;
        Assert.True(await _catalog.PlayAsync(inside[1].Id, default));
        Assert.Equal(1, _played!.Value.Index);
        Assert.Equal(ids, _played.Value.Ids);
    }

    [Fact]
    public async Task Queue_Shuffle_Search_AndInvalidIds()
    {
        var ids = new TrackId[5];
        await _repo.QueryTrackIdsAsync(TrackQuery.All, 0, ids, default);

        // Sin cola, «reproduce música» mezcla la biblioteca.
        Assert.True(await _catalog.PlaySearchAsync(null, default));
        Assert.True(_played!.Value.Shuffle);
        Assert.Equal(30, _played.Value.Ids.Length);
        Assert.InRange(_played.Value.Index, 0, 29);

        _queue.SetQueue(ids, 0);
        IReadOnlyList<BrowseItem> queue = await _catalog.GetChildrenAsync(MediaBrowseCatalog.Queue, default);
        Assert.Equal(5, queue.Count);
        Assert.True(await _catalog.PlayAsync(queue[3].Id, default));
        Assert.Equal(3, _queueIndex);

        // Con cola, «reproduce música» la continúa.
        Assert.True(await _catalog.PlaySearchAsync("  ", default));
        Assert.Equal(1, _resumed);

        // Búsqueda por voz.
        _played = null;
        Assert.True(await _catalog.PlaySearchAsync("Título 12", default));
        Assert.Equal(0, _played!.Value.Index);
        Assert.Equal("Título 12", (await _repo.GetTrackAsync(_played.Value.Ids[0], default))!.Metadata.Title);
        Assert.False(await _catalog.PlaySearchAsync("zzzz no existe", default));

        // Ids manipulados o caducados: no se reproduce nada y no se lanza.
        _played = null;
        foreach (string bad in new[] { "", "t:", "t:-1:queue", "t:9999999:queue", "t:abc:queue", "t:3", "t:3:", "t:40:queue", "t:0:no-existe", "x:1:queue", "t:0:al:%%%" })
        {
            Assert.False(await _catalog.PlayAsync(bad, default));
        }

        Assert.Null(_played);
        Assert.True(MediaBrowseCatalog.TryParseTrackNode("t:12:pl:3", out int index, out string parent));
        Assert.Equal(12, index);
        Assert.Equal("pl:3", parent);

        // Nombres con caracteres raros sobreviven a la codificación del id.
        await _repo.UpsertTracksAsync([TrackFactory.Make(500, path: "/m/raro.mp3") with
        {
            Metadata = TrackMetadata.Empty with { Title = "Rara", Artist = "AC/DC: ¿Qué? + ñ", Album = "Álbum / con : cosas ?" },
        }], default);
        IReadOnlyList<BrowseItem> albums = await _catalog.GetChildrenAsync(MediaBrowseCatalog.Albums, default);
        BrowseItem odd = albums.Single(a => a.Title == "Álbum / con : cosas ?");
        Assert.Equal("Rara", Assert.Single(await _catalog.GetChildrenAsync(odd.Id, default)).Title);
        Assert.DoesNotContain('/', odd.Id[3..]);
        Assert.DoesNotContain('+', odd.Id[3..]);
    }
}
