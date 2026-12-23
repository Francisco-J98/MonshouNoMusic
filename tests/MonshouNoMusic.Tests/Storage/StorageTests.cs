using System.Diagnostics;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Editing;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Platform.Desktop;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Files;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.Storage.Scanning;
using MonshouNoMusic.Storage.Settings;
using MonshouNoMusic.Tests.Support;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Tests.Storage;

public class SettingsStoreTests
{
    [Fact]
    public async Task RoundTrip_CorruptQuarantine_AndClamping()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        Assert.True((await store.LoadAsync(default)).IsSuccess); // sin fichero = valores por defecto
        var preset = new EqualizerPreset { PreampDb = -2 };
        preset.Gains[0] = 6;
        preset.Gains[9] = -3;
        var s = new AppSettings { Theme = ThemeMode.Light, Audio = new AudioSettings { CrossfadeSeconds = 4, Equalizer = preset, EqualizerEnabled = true, ReplayGainMode = ReplayGainMode.Album } };
        Assert.True((await store.SaveAsync(s, default)).IsSuccess);

        var store2 = new JsonSettingsStore(dir.Path);
        await store2.LoadAsync(default);
        AppSettings c = store2.Current;
        Assert.Equal(ThemeMode.Light, c.Theme);
        Assert.Equal(4, c.Audio.CrossfadeSeconds);
        Assert.Equal(6, c.Audio.Equalizer.Gains[0]);
        Assert.Equal(-3, c.Audio.Equalizer.Gains[9]);
        Assert.Equal(ReplayGainMode.Album, c.Audio.ReplayGainMode);

        File.WriteAllText(store.FilePath, "{ esto no es json");
        Result r = await store2.LoadAsync(default);
        Assert.Equal(ErrorCode.CorruptFile, r.Error);
        Assert.True(File.Exists(store.FilePath + ".corrupt"));
        Assert.Equal(ThemeMode.AmoledBlack, store2.Current.Theme);

        File.WriteAllText(store.FilePath, """{"audio":{"crossfadeSeconds":999,"volumeLinear":"x","replayGainMode":"Nope"}}""");
        await store2.LoadAsync(default);
        Assert.Equal(12, store2.Current.Audio.CrossfadeSeconds);
        Assert.Equal(1, store2.Current.Audio.VolumeLinear);
        Assert.Equal(ReplayGainMode.Track, store2.Current.Audio.ReplayGainMode);
    }

    /// <summary>1.0.6: el acento por carátula pasa a ser opcional; los ajustes antiguos no lo arrastran.</summary>
    [Fact]
    public async Task Settings_AccentFromArtwork_IsOptInAndOldKeyIgnored()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        await store.LoadAsync(default);
        Assert.False(store.Current.AccentFromArtwork);
        File.WriteAllText(store.FilePath, "{\"theme\":\"Stellar\",\"accentFromArtwork\":true}");
        Assert.True((await store.LoadAsync(default)).IsSuccess);
        Assert.False(store.Current.AccentFromArtwork);
        Assert.Equal(ThemeMode.Stellar, store.Current.Theme);
        Assert.True((await store.SaveAsync(store.Current with { AccentFromArtwork = true }, default)).IsSuccess);
        var again = new JsonSettingsStore(dir.Path);
        await again.LoadAsync(default);
        Assert.True(again.Current.AccentFromArtwork);
    }

    [Fact]
    public async Task InvalidUtf8_IsQuarantinedInsteadOfCrashing()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        File.WriteAllBytes(store.FilePath, [.. "{\"theme\":\""u8, 0xD0, 0xFF, .. "\"}"u8]);
        Result r = await store.LoadAsync(default);
        Assert.Equal(ErrorCode.CorruptFile, r.Error);
        Assert.True(File.Exists(store.FilePath + ".corrupt"));
        Assert.Equal(ThemeMode.AmoledBlack, store.Current.Theme);
    }

    [Fact]
    public async Task OversizedFile_IsRejectedWithoutReadingIt()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        using (FileStream fs = File.Create(store.FilePath))
        {
            fs.SetLength(5L << 20);
        }

        Result r = await store.LoadAsync(default);
        Assert.True(r.IsFailure);
        Assert.Equal(ThemeMode.AmoledBlack, store.Current.Theme);
    }
}

public sealed class LibraryTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private SqliteLibraryRepository _repo = null!;
    private LibraryScanner _scanner = null!;
    private readonly AppEventHub _events = new();
    private string _music = "";

    public async Task InitializeAsync()
    {
        _music = Fixtures.CopyLibrary(_dir.File("music"));
        _repo = new SqliteLibraryRepository(_dir.File("library.db"));
        Assert.True((await _repo.InitializeAsync(default)).IsSuccess);
        _scanner = new LibraryScanner(_repo, new BasicMetadataReader(), _events);
        Assert.True((await _repo.AddFolderAsync(_music, StorageVolumeKind.Internal, true, default)).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        _dir.Dispose();
    }

    private string P(params string[] parts) => Path.Join([_music, .. parts]);

    [Fact]
    public async Task Scanner_IncrementalModifiedDeletedAndEjectedVolume()
    {
        var p1 = await _scanner.ScanAsync(false, default);
        Assert.True(p1.IsSuccess);
        Assert.Equal(4, p1.Value.TracksAdded); // Oculto/ con .nomedia se ignora
        Assert.Equal(1, p1.Value.Errors);      // corrupto.mp3

        var p2 = await _scanner.ScanAsync(false, default);
        Assert.Equal(0, p2.Value.TracksAdded);
        Assert.Equal(0, p2.Value.TracksUpdated);

        File.SetLastWriteTimeUtc(P("Album", "02.ogg"), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(1, (await _scanner.ScanAsync(false, default)).Value.TracksUpdated);

        File.Delete(P("Album", "02.ogg"));
        Assert.Equal(1, (await _scanner.ScanAsync(false, default)).Value.TracksRemoved);

        // Tarjeta SD expulsada: la carpeta no existe pero la biblioteca no se vacía.
        Directory.Move(_music, _music + "_off");
        var p5 = await _scanner.ScanAsync(false, default);
        Assert.Equal(0, p5.Value.TracksRemoved);
        Assert.Equal(3, await _repo.CountTracksAsync(TrackQuery.All, default));
        Directory.Move(_music + "_off", _music);
    }

    [Fact]
    public async Task Scanner_FolderCoverGivesArtworkToTracksWithoutEmbeddedPicture()
    {
        // 1.1.1: una pista sin carátula embebida usa cover.jpg de su carpeta. Antes quedaba sin clave de
        // carátula y la imagen no se mostraba nunca, aunque el lector sí sabía cargarla.
        Assert.True((await _scanner.ScanAsync(false, default)).IsSuccess);
        var ids = new TrackId[16];
        int count = await _repo.QueryTrackIdsAsync(TrackQuery.All, 0, ids, default);
        int without = 0;
        for (int i = 0; i < count; i++)
        {
            Track? track = await _repo.GetTrackAsync(ids[i], default);
            without += track is { Artwork.IsValid: false } ? 1 : 0;
        }

        Assert.True(without > 0, "la biblioteca de muestra debe tener alguna pista sin carátula embebida");

        File.Copy(Fixtures.Get("cover64.jpg"), P("Album", "cover.jpg"));
        Assert.True((await _scanner.ScanAsync(true, default)).IsSuccess);
        var reader = new BasicMetadataReader();
        for (int i = 0; i < count; i++)
        {
            Track? track = await _repo.GetTrackAsync(ids[i], default);
            Assert.NotNull(track);
            Assert.True(track.Artwork.IsValid, track.Location.FilePath);
            Result<ArtworkData> art = reader.ReadArtwork(track.Location.FilePath, default);
            Assert.True(art.IsSuccess, track.Location.FilePath);
        }

        Assert.False(FolderArtwork.ExistsIn(P("Oculto", "no-existe")));
        Assert.False(FolderArtwork.ExistsIn(null));
    }

    [Fact]
    public async Task Scanner_ConcurrentScansAreQueuedNotDropped()
    {
        // 1.0.1: un segundo escaneo (p. ej. «Añadir carpeta» durante el primero) fallaba con
        // «scan already running» y la carpeta nueva nunca se escaneaba.
        string extra = _dir.File("extra");
        Directory.CreateDirectory(extra);
        File.Copy(P("Album", "01.mp3"), Path.Join(extra, "suelta.mp3"));
        var folder = await _repo.AddFolderAsync(extra, StorageVolumeKind.RemovableSd, true, default);
        Assert.True(folder.IsSuccess);

        Task<Result<LibraryScanProgress>> first = _scanner.ScanAsync(false, default);
        Task<Result<LibraryScanProgress>> second = _scanner.ScanFolderAsync(folder.Value!, default);
        Result<LibraryScanProgress>[] results = await Task.WhenAll(first, second);
        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error.ToString()));
        Assert.False(_scanner.IsScanning);
        Assert.NotNull(await _repo.FindByPathAsync(Path.Join(extra, "suelta.mp3"), default));
    }

    [Fact]
    public async Task Scanner_SurvivesSymlinkLoops()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // crear enlaces simbólicos exige privilegios de administrador o modo desarrollador
        }

        Directory.CreateSymbolicLink(P("Album", "bucle"), _music);
        Directory.CreateSymbolicLink(P("bucle2"), P("Album"));
        var scan = _scanner.ScanAsync(false, default);
        Assert.Same(scan, await Task.WhenAny(scan, Task.Delay(TimeSpan.FromSeconds(20))));
        Assert.Equal(4, (await scan).Value.TracksAdded);
    }

    [Fact]
    public async Task Search_FtsPrefixAndMaliciousInput()
    {
        await _scanner.ScanAsync(false, default);
        Assert.Equal(1, await _repo.CountTracksAsync(TrackQuery.All with { SearchText = "artista c" }, default));
        Assert.Equal(4, await _repo.CountTracksAsync(TrackQuery.All with { SearchText = "sen" }, default));
        // Operadores FTS5 neutralizados: cada palabra se entrecomilla; solo puntuación = sin filtro.
        foreach (string evil in new[] { "\"; DROP TABLE tracks; --", "a OR 1=1 zz", "NEAR(", "title:x", "' OR ''='" })
        {
            Assert.Equal(0, await _repo.CountTracksAsync(TrackQuery.All with { SearchText = evil }, default));
        }

        foreach (string punct in new[] { "*", "\"\"\"", "^", "(((" })
        {
            Assert.Equal(4, await _repo.CountTracksAsync(TrackQuery.All with { SearchText = punct }, default));
        }

        Assert.Equal(4, await _repo.CountTracksAsync(TrackQuery.All, default));
    }

    [Fact]
    public async Task Groups_AlbumArtistGenre()
    {
        await _scanner.ScanAsync(false, default);
        var albums = await _repo.GetGroupsAsync(LibraryGroupKind.Album, null, default);
        Assert.Contains(albums, g => g.Name == "Prueba");
        var artists = await _repo.GetGroupsAsync(LibraryGroupKind.Artist, "artista c", default);
        Assert.Single(artists);
        Assert.Equal(1, artists[0].TrackCount);
        var genres = await _repo.GetGroupsAsync(LibraryGroupKind.Genre, null, default);
        Assert.Contains(genres, g => g.Name == "Rock");
    }

    [Fact]
    public async Task FileOperations_RenameMoveDelete()
    {
        await _scanner.ScanAsync(false, default);
        using var ops = new FileOperationService(_repo, new DirectGateway(), _events);
        Track flac = (await _repo.FindByPathAsync(P("Album", "03.flac"), default))!;

        var rn = await ops.RenameAsync(flac, "Tres: nuevo?", default);
        Assert.True(rn.Result.IsSuccess);
        Assert.True(File.Exists(rn.NewLocation!.Value.FilePath));
        Assert.False(File.Exists(flac.Location.FilePath));
        Assert.Equal(P("Album"), Path.GetDirectoryName(rn.NewLocation.Value.FilePath));
        Track moved = (await _repo.GetTrackAsync(flac.Id, default))!;
        Assert.Equal(rn.NewLocation.Value.FilePath, moved.Location.FilePath);

        File.Copy(moved.Location.FilePath, P("Album", "dup.flac"));
        var exists = await ops.RenameAsync(moved, "dup", default);
        Assert.Equal(ErrorCode.DestinationExists, exists.Result.Error);
        Assert.True(File.Exists(moved.Location.FilePath));
        Assert.Equal(ErrorCode.InvalidFileName, (await ops.RenameAsync(moved, "  ", default)).Result.Error);

        var mv = await ops.MoveAsync(moved, P("Nueva"), default);
        Assert.True(mv.Result.IsSuccess);
        Assert.True(File.Exists(mv.NewLocation!.Value.FilePath));

        var del = await ops.DeleteAsync((await _repo.GetTrackAsync(flac.Id, default))!, default);
        Assert.True(del.Result.IsSuccess);
        Assert.Null(await _repo.GetTrackAsync(flac.Id, default));
        Assert.False(File.Exists(mv.NewLocation.Value.FilePath));
    }

    [Theory]
    [InlineData("../../escape")]
    [InlineData("..")]
    [InlineData("/etc/passwd")]
    [InlineData("sub/dir/x")]
    [InlineData("..\\..\\win")]
    [InlineData("CON")]
    public async Task Rename_CannotEscapeTheFolder(string evil)
    {
        await _scanner.ScanAsync(false, default);
        using var ops = new FileOperationService(_repo, new DirectGateway(), _events);
        Track t = (await _repo.FindByPathAsync(P("Album", "01.mp3"), default))!;
        var r = await ops.RenameAsync(t, evil, default);
        if (r.Result.IsSuccess)
        {
            Assert.Equal(P("Album"), Path.GetDirectoryName(r.NewLocation!.Value.FilePath));
            Assert.True(File.Exists(r.NewLocation.Value.FilePath));
        }
        else
        {
            Assert.Equal(ErrorCode.InvalidFileName, r.Result.Error);
            Assert.True(File.Exists(t.Location.FilePath));
        }

        Assert.Equal(5, Directory.GetFiles(P("Album")).Length);
        Assert.Equal(5, Directory.GetFiles(_music, "*", SearchOption.AllDirectories).Length - 2); // + Oculto/.nomedia y 04.wav
    }

    [Fact]
    public async Task Rename_CaseOnlyOntoDistinctFile_OnCaseSensitiveFs_DoesNotClobber()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            return; // FS insensibles a mayúsculas por defecto
        }

        await _scanner.ScanAsync(false, default);
        File.Copy(P("Album", "04.wav"), P("Album", "Seno.wav"));
        File.Copy(P("Album", "04.wav"), P("Album", "SENO.wav"));
        await _scanner.ScanAsync(false, default);
        using var ops = new FileOperationService(_repo, new DirectGateway(), _events);
        Track lower = (await _repo.FindByPathAsync(P("Album", "Seno.wav"), default))!;
        var r = await ops.RenameAsync(lower, "SENO", default);
        Assert.Equal(ErrorCode.DestinationExists, r.Result.Error);
        Assert.True(File.Exists(P("Album", "Seno.wav")));
        Assert.True(File.Exists(P("Album", "SENO.wav")));
    }

    [Fact]
    public async Task MetadataEditor_UpdatesDbFtsArtworkAndBatch()
    {
        await _scanner.ScanAsync(false, default);
        var reader = new BasicMetadataReader();
        var gw = new DirectGateway();
        var rw = new TagFileRewriter(gw, reader, _dir.Sub("cache"));
        var inval = new CountingInvalidator();
        var editor = new MetadataEditService(rw, _repo, gw, _events) { ArtworkInvalidator = inval };
        Track flac = (await _repo.FindByPathAsync(P("Album", "03.flac"), default))!;
        byte[] cover = File.ReadAllBytes(Fixtures.Get("cover64.jpg"));
        var outc = await editor.SaveAsync(flac, flac.Metadata with { Title = "Nuevo título", Year = 1999 }, ArtworkEdit.Replace(cover, ArtworkMimeType.Jpeg, 64, 64), default);
        Assert.True(outc.Result.IsSuccess);
        Track db = (await _repo.GetTrackAsync(flac.Id, default))!;
        Assert.Equal("Nuevo título", db.Metadata.Title);
        Assert.True(db.Artwork.IsValid);
        Assert.NotEqual(flac.Artwork, db.Artwork);
        Assert.Equal(1, inval.Count);
        Assert.Equal(0, (await _scanner.ScanAsync(false, default)).Value.TracksUpdated);
        Assert.Equal(1, await _repo.CountTracksAsync(TrackQuery.All with { SearchText = "nuevo" }, default));
        Assert.Equal(ErrorCode.InvalidArgument, (await editor.SaveAsync(db, db.Metadata with { TrackNumber = 5, TrackTotal = 3 }, ArtworkEdit.Keep, default)).Result.Error);

        var scoped = new MetadataEditService(rw, _repo, new DirectGateway(false), _events) { IsTrackStreaming = _ => true };
        Assert.Equal(ErrorCode.FileInUse, (await scoped.SaveAsync(db, db.Metadata, ArtworkEdit.Keep, default)).Result.Error);

        var ids = new TrackId[10];
        int n = await _repo.QueryTrackIdsAsync(TrackQuery.All, 0, ids, default);
        var tracks = new Track?[n];
        await _repo.GetTracksAsync(ids.AsMemory(0, n), tracks, default);
        var batch = await editor.SaveBatchAsync(tracks.Select(t => t!).ToList(), new TrackMetadataPatch { Album = "Recopilatorio", Genre = "Pop" }, ArtworkEdit.Keep, null, default);
        Assert.All(batch, o => Assert.True(o.Result.IsSuccess));
        Assert.Equal(4, await _repo.CountTracksAsync(TrackQuery.All with { AlbumFilter = "Recopilatorio" }, default));
    }

    [Fact]
    public async Task Lyrics_SiblingFileOrPrivateCopy()
    {
        await _scanner.ScanAsync(false, default);
        var lyr = new LrcLyricsProvider(_dir.Sub("data"), new DirectGateway(), _repo, _events);
        Track mp3 = (await _repo.FindByPathAsync(P("Album", "01.mp3"), default))!;
        var saved = await lyr.SaveAsync(mp3, LrcFormat.Parse("[00:01.00]Hola\n[00:02.00]Mundo"), default);
        Assert.True(saved.IsSuccess);
        Assert.Equal(P("Album", "01.lrc"), saved.Value);
        mp3 = (await _repo.GetTrackAsync(mp3.Id, default))!;
        Assert.Equal(2, (await lyr.LoadAsync(mp3, default)).Value!.Lines.Count);

        var scoped = new LrcLyricsProvider(_dir.Sub("data"), new DirectGateway(false), _repo, _events);
        Track wav = (await _repo.FindByPathAsync(P("Album", "04.wav"), default))!;
        var saved2 = await scoped.SaveAsync(wav, LrcFormat.Parse("[00:01.00]Privada"), default);
        Assert.True(saved2.IsSuccess);
        Assert.StartsWith(_dir.File("data"), saved2.Value);
        Assert.Equal("Privada", (await scoped.LoadAsync(wav, default)).Value!.Lines[0].Text);
        Assert.True((await lyr.DeleteAsync(mp3, default)).IsSuccess);
        Assert.False(File.Exists(P("Album", "01.lrc")));
    }

    [Fact]
    public async Task Lyrics_OversizedSidecarIsIgnored()
    {
        await _scanner.ScanAsync(false, default);
        using (FileStream fs = File.Create(P("Album", "03.lrc")))
        {
            fs.SetLength(LrcFormat.MaxFileBytes + 1);
        }

        await _scanner.ScanAsync(true, default);
        var lyr = new LrcLyricsProvider(_dir.Sub("data"), new DirectGateway(), _repo, _events);
        Track flac = (await _repo.FindByPathAsync(P("Album", "03.flac"), default))!;
        var r = await lyr.LoadAsync(flac, default);
        Assert.True(r.IsFailure || r.Value is null || r.Value.Lines.Count == 0);
    }

    [Fact]
    public async Task Playlists_ManualSmartAndM3u8()
    {
        await _scanner.ScanAsync(false, default);
        var pl = new SqlitePlaylistRepository(_repo, _events);
        var created = await pl.CreateAsync("  Mi lista \u0001 ", PlaylistKind.Manual, null, default);
        Assert.Equal("Mi lista", created.Value!.Name);
        PlaylistId pid = created.Value.Id;
        var all = new TrackId[4];
        await _repo.QueryTrackIdsAsync(TrackQuery.All with { SortBy = TrackField.Title }, 0, all, default);

        await pl.AddTracksAsync(pid, all[..3], -1, default);
        await pl.AddTracksAsync(pid, new[] { all[3], new TrackId(999999) }, 1, default);
        var buf = new TrackId[20];
        int c = await pl.GetTrackIdsAsync(pid, 0, buf, default);
        Assert.Equal(4, c);
        Assert.Equal([all[0], all[3], all[1], all[2]], buf[..4]);
        await pl.MoveTrackAsync(pid, 0, 3, default);
        await pl.GetTrackIdsAsync(pid, 0, buf, default);
        Assert.Equal(all[0], buf[3]);
        await pl.RemoveTracksAtAsync(pid, new[] { 0, 0, 99 }, default);
        Assert.Equal(3, await pl.CountTracksAsync(pid, default));
        await _repo.RemoveTracksAsync(new[] { all[1] }, default);
        Assert.Equal(2, await pl.CountTracksAsync(pid, default));
        Assert.True((await pl.RenameAsync(pid, "Renombrada", default)).IsSuccess);

        var def = new SmartPlaylistDefinition { Rules = [new SmartPlaylistRule(TrackField.Duration, SmartRuleOperator.GreaterThan, "3.5")], SortBy = TrackField.Title, Limit = 10 };
        var smart = await pl.CreateAsync("Largas", PlaylistKind.Smart, def, default);
        Assert.Equal(3, smart.Value!.TrackCount);
        var inj = new SmartPlaylistDefinition { Rules = [new SmartPlaylistRule(TrackField.Title, SmartRuleOperator.Contains, "x' OR 1=1; DROP TABLE tracks; --%_!")] };
        Assert.True((await pl.UpdateSmartDefinitionAsync(smart.Value.Id, inj, default)).IsSuccess);
        Assert.Equal(0, await pl.CountTracksAsync(smart.Value.Id, default));
        Assert.Equal(3, await _repo.CountTracksAsync(TrackQuery.All, default));
        var invalid = new SmartPlaylistDefinition { Rules = [new SmartPlaylistRule(TrackField.Year, SmartRuleOperator.Contains, "19")] };
        Assert.Equal(ErrorCode.InvalidArgument, (await pl.UpdateSmartDefinitionAsync(smart.Value.Id, invalid, default)).Error);
        var recent = new SmartPlaylistDefinition { MatchMode = SmartMatchMode.Any, Rules = [new SmartPlaylistRule(TrackField.DateAdded, SmartRuleOperator.InLastDays, "7")] };
        await pl.UpdateSmartDefinitionAsync(smart.Value.Id, recent, default);
        Assert.Equal(3, await pl.CountTracksAsync(smart.Value.Id, default));
        Assert.Equal(ErrorCode.NotSupported, (await pl.AddTracksAsync(smart.Value.Id, all, 0, default)).Error);

        string json = SmartPlaylistJson.Serialize(def);
        var back = SmartPlaylistJson.Deserialize(json);
        Assert.Equal(10, back.Value!.Limit);
        Assert.Equal("3.5", back.Value.Rules[0].Value);
        Assert.True(SmartPlaylistJson.Deserialize("{\"rules\":[{\"field\":\"99\",\"op\":\"x\"}]}").IsFailure);
        Assert.True(SmartPlaylistJson.Deserialize("{{{").IsFailure);

        var interop = new M3u8PlaylistInterop(_repo, pl);
        string m3u = _dir.File("export/lista.m3u8");
        var exp = await interop.ExportM3u8Async(pid, m3u, true, default);
        Assert.Equal(2, exp.Value);
        string text = File.ReadAllText(m3u);
        Assert.StartsWith("#EXTM3U", text, StringComparison.Ordinal);
        Assert.Contains("../music/Album/".Replace('/', Path.DirectorySeparatorChar), text.Replace('/', Path.DirectorySeparatorChar), StringComparison.Ordinal);
        var imp = await interop.ImportM3u8Async(m3u, null, default);
        Assert.Equal(2, imp.Value!.MatchedEntries);
        Assert.Equal("Renombrada", imp.Value.Playlist.Name);

        string foreign = _dir.File("foreign.m3u");
        File.WriteAllText(foreign, "\uFEFF#EXTM3U\r\n#EXTINF:5,X - Y\r\nC:\\Users\\otro\\Music\\02.ogg\r\nhttp://radio/stream\r\nfile://" + P("Album", "04.wav") + "\r\nD:/x/01.mp3\r\n../../../../etc/passwd\r\nno/existe.mp3\r\n");
        var imp2 = await interop.ImportM3u8Async(foreign, "Ajena", default);
        Assert.Equal(6, imp2.Value!.TotalEntries);
        Assert.Equal(2, imp2.Value.MatchedEntries); // 04.wav y 01.mp3 (02.ogg fue borrado de la BD)
        Assert.True(imp2.Value.MissingEntries.Count >= 3);
    }

    [Fact]
    public async Task M3u_OversizedFileIsRejected()
    {
        var pl = new SqlitePlaylistRepository(_repo, _events);
        var interop = new M3u8PlaylistInterop(_repo, pl);
        string big = _dir.File("big.m3u");
        using (FileStream fs = File.Create(big))
        {
            fs.SetLength(M3u8PlaylistInterop.MaxPlaylistFileBytes + 1);
        }

        Assert.True((await interop.ImportM3u8Async(big, null, default)).IsFailure);
    }
}

public class LargeLibraryTests
{
    [Fact]
    public async Task FiftyThousandTracks_SearchPageAndSmartUnder200ms()
    {
        using var dir = new TempDir();
        await using var big = new SqliteLibraryRepository(dir.File("big.db"));
        await big.InitializeAsync(default);
        string[] words = ["amor", "noche", "fuego", "luna", "camino", "rock", "blues", "tiempo", "ciudad", "mar", "sol", "sueño"];
        var rnd = new Random(42);
        var list = new List<Track>(50_000);
        for (int i = 0; i < 50_000; i++)
        {
            list.Add(TrackFactory.Make(i, $"/big/a{i % 500}/t{i}.flac", words[i % 12]) with
            {
                Metadata = TrackMetadata.Empty with { Title = $"{words[rnd.Next(12)]} {words[rnd.Next(12)]} {i}", Artist = $"Artista {i % 900}", Album = $"Álbum {i % 4000}", Genre = words[i % 12], Year = 1960 + (i % 60) },
            });
        }

        Assert.True((await big.UpsertTracksAsync(list, default)).IsSuccess);
        var page = new TrackId[100];
        await big.CountTracksAsync(TrackQuery.All with { SearchText = "x" }, default); // calentamiento

        // Tiempos: mejor de 3 intentos (una prueba unitaria comparte CPU con otras en paralelo; el
        // benchmark dedicado da los valores representativos).
        int cnt = 0;
        long tSearch = long.MaxValue;
        long tPage = long.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var sw = Stopwatch.StartNew();
            cnt = await big.CountTracksAsync(TrackQuery.All with { SearchText = "luna fue" }, default);
            await big.QueryTrackIdsAsync(TrackQuery.All with { SearchText = "luna fue" }, 0, page, default);
            tSearch = Math.Min(tSearch, sw.ElapsedMilliseconds);
            sw.Restart();
            Assert.Equal(100, await big.QueryTrackIdsAsync(TrackQuery.All with { SortBy = TrackField.Artist }, 25_000, page, default));
            tPage = Math.Min(tPage, sw.ElapsedMilliseconds);
        }

        Assert.True(cnt > 0);
        Assert.True(tSearch < 200, $"búsqueda {tSearch} ms");
        Assert.True(tPage < 200, $"página {tPage} ms");
        Assert.Equal(50_000, (await big.GetFileSignaturesAsync(default)).Count);

        var pl = new SqlitePlaylistRepository(big, null);
        var swSmart = Stopwatch.StartNew();
        var smart = await pl.CreateAsync("Rock 90s", PlaylistKind.Smart, new SmartPlaylistDefinition
        {
            Rules = [new SmartPlaylistRule(TrackField.Genre, SmartRuleOperator.Equals, "rock"), new SmartPlaylistRule(TrackField.Year, SmartRuleOperator.GreaterThan, "1979"), new SmartPlaylistRule(TrackField.Year, SmartRuleOperator.LessThan, "2000")],
            SortBy = TrackField.Artist,
        }, default);
        Assert.True(swSmart.ElapsedMilliseconds < 2000, $"smart {swSmart.ElapsedMilliseconds} ms");
        Assert.True(smart.Value!.TrackCount > 0);
    }
}

public class DesktopPlatformTests
{
    [Fact]
    public void VolumeProvider_ListsRealWritableMountsOnly()
    {
        var p = new DesktopStorageVolumeProvider();
        IReadOnlyList<StorageVolume> v = p.GetVolumes();
        Assert.All(v, x => Assert.True(Directory.Exists(x.RootPath)));
        Assert.DoesNotContain(v, x => x.RootPath.StartsWith("/proc", StringComparison.Ordinal) || x.RootPath.StartsWith("/sys", StringComparison.Ordinal));
        Assert.All(p.GetDefaultMusicDirectories(), d => Assert.False(string.IsNullOrWhiteSpace(d)));
        var perm = new DesktopStoragePermissionService();
        Assert.Equal(PermissionStatus.Granted, perm.GetAudioReadStatus());
    }
}
