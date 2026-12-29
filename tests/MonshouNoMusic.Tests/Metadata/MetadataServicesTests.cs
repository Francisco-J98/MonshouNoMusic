using System.Buffers;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.Metadata.Editing;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Metadata;

/// <summary>Servicios de metadatos sobre ficheros y base de datos SQLite reales.</summary>
public sealed class MetadataServicesTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly AppEventHub _events = new();
    private readonly BasicMetadataReader _reader = new();
    private SqliteLibraryRepository _repo = null!;

    public async Task InitializeAsync()
    {
        _repo = new SqliteLibraryRepository(_dir.File("library.db"));
        Assert.True((await _repo.InitializeAsync(default)).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _repo.DisposeAsync();
        _dir.Dispose();
    }

    private async Task<Track> Add(string name, string? source = null)
    {
        string path = _dir.File(name);
        File.Copy(Fixtures.Get("TagMatrix", source ?? name), path, overwrite: true);
        MetadataReadResult r = _reader.Read(path, default).Value!;
        Track track = TrackFactory.Make(1, path) with { Metadata = r.Metadata, Audio = r.Audio };
        Assert.True((await _repo.UpsertTracksAsync([track], default)).IsSuccess);
        return (await _repo.FindByPathAsync(path, default))!;
    }

    private MetadataEditService Editor(bool inPlace = true) =>
        new(new TagFileRewriter(new DirectGateway(inPlace), _reader, _dir.Sub("cache")), _repo, new DirectGateway(inPlace), _events);

    private sealed class Steps(Action<int> onStep) : IProgress<int>
    {
        public void Report(int value) => onStep(value);
    }

    [Fact]
    public async Task Edit_WhileStreaming_DependsOnTheGateway()
    {
        Track track = await Add("v24_enc3.mp3");
        TrackMetadata wanted = track.Metadata with { Title = "Sonando" };

        // En Android el fichero que suena no se puede sobrescribir; en escritorio se reemplaza sin tocar el abierto.
        using MetadataEditService blocked = Editor(inPlace: false);
        blocked.IsTrackStreaming = id => id == track.Id;
        Assert.Equal(ErrorCode.FileInUse, (await blocked.SaveAsync(track, wanted, ArtworkEdit.Keep, default)).Result.Error);
        blocked.IsTrackStreaming = _ => false;
        Assert.True((await blocked.SaveAsync(track, wanted, ArtworkEdit.Keep, default)).Result.IsSuccess);

        using MetadataEditService desktop = Editor();
        desktop.IsTrackStreaming = _ => true;
        MetadataEditOutcome o = await desktop.SaveAsync(track, wanted with { Title = "  Con espacios " }, ArtworkEdit.Keep, default);
        Assert.True(o.Result.IsSuccess);
        Assert.Equal("Con espacios", o.Updated!.Metadata.Title);
        Assert.Equal("Con espacios", (await _repo.GetTrackAsync(track.Id, default))!.Metadata.Title);
        Assert.Equal(new FileInfo(track.Location.FilePath).Length, o.Updated.FileSizeBytes);
    }

    [Fact]
    public async Task Edit_RejectsWithoutTouchingTheFile()
    {
        Track track = await Add("v24_enc3.mp3");
        byte[] before = File.ReadAllBytes(track.Location.FilePath);
        using MetadataEditService editor = Editor();
        Track unwritable = track with { Audio = track.Audio with { Format = (AudioFormat)200 } };
        Assert.Equal(ErrorCode.UnsupportedFormat, (await editor.SaveAsync(unwritable, track.Metadata, ArtworkEdit.Keep, default)).Result.Error);
        Assert.Equal(ErrorCode.InvalidArgument, (await editor.SaveAsync(track, track.Metadata with { Year = -1 }, ArtworkEdit.Keep, default)).Result.Error);
        Assert.Empty(await editor.SaveBatchAsync([track], new TrackMetadataPatch(), ArtworkEdit.Keep, null, default));
        Assert.Equal(before, File.ReadAllBytes(track.Location.FilePath));

        File.Delete(track.Location.FilePath);
        MetadataEditOutcome missing = await editor.SaveAsync(track, track.Metadata with { Title = "x" }, ArtworkEdit.Keep, default);
        Assert.True(missing.Result.IsFailure);
        Assert.Null(missing.Updated);
        Assert.Equal(track.Metadata.Title, (await _repo.GetTrackAsync(track.Id, default))!.Metadata.Title);
    }

    [Fact]
    public async Task Batch_ReportsProgressAndStopsWhenCancelled()
    {
        Track[] tracks = [await Add("a.mp3", "v24_enc0.mp3"), await Add("b.mp3", "v24_enc3.mp3"), await Add("c.mp3", "v23_enc1.mp3")];
        using MetadataEditService editor = Editor();
        using var cts = new CancellationTokenSource();
        var steps = new List<int>();
        var progress = new Steps(n =>
        {
            steps.Add(n);
            if (n == 2)
            {
                cts.Cancel();
            }
        });
        IReadOnlyList<MetadataEditOutcome> outcomes = await editor.SaveBatchAsync(tracks, new TrackMetadataPatch { Album = "Lote" }, ArtworkEdit.Keep, progress, cts.Token);
        Assert.Equal([1, 2], steps);
        Assert.Equal([ErrorCode.None, ErrorCode.None, ErrorCode.Cancelled], outcomes.Select(o => o.Result.Error));
        Assert.Equal(tracks.Select(t => t.Id), outcomes.Select(o => o.TrackId));
        Assert.Equal("Lote", _reader.Read(tracks[1].Location.FilePath, default).Value!.Metadata.Album);
        Assert.Equal("Obra", _reader.Read(tracks[2].Location.FilePath, default).Value!.Metadata.Album);
        Assert.Equal("Ñandú", _reader.Read(tracks[0].Location.FilePath, default).Value!.Metadata.Title);

        // Tras cancelar, el servicio sigue disponible.
        Assert.True((await editor.SaveAsync(tracks[2], tracks[2].Metadata with { Title = "Sigue" }, ArtworkEdit.Remove, default)).Result.IsSuccess);
        Assert.False(_reader.Read(tracks[2].Location.FilePath, default).Value!.HasEmbeddedArtwork);
    }

    [Fact]
    public async Task Lyrics_PreferFileThenPrivateCopyThenEmbedded()
    {
        Track track = await Add("v24_enc3.mp3");
        var lyrics = new LrcLyricsProvider(_dir.Sub("data"), new DirectGateway(), _repo, _events);
        LyricsDocument embedded = (await lyrics.LoadAsync(track, default)).Value!;
        Assert.Equal((LyricsSource.Embedded, "uno"), (embedded.Source, embedded.Lines[0].Text));

        var scoped = new LrcLyricsProvider(_dir.Sub("data"), new DirectGateway(false), _repo, _events);
        Result<string> saved = await scoped.SaveAsync(track, LrcFormat.Parse("[00:01.00]privada"), default);
        Assert.StartsWith(_dir.File("data"), saved.Value);
        Assert.False(File.Exists(_dir.File("v24_enc3.lrc")));
        Assert.Equal("privada", (await lyrics.LoadAsync(track, default)).Value!.Lines[0].Text);

        Assert.Equal(_dir.File("v24_enc3.lrc"), (await lyrics.SaveAsync(track, LrcFormat.Parse("[00:01.00]hermana"), default)).Value);
        Assert.False(File.Exists(saved.Value));
        LyricsDocument sibling = (await lyrics.LoadAsync(track, default)).Value!;
        Assert.Equal((LyricsSource.LrcFile, "hermana", _dir.File("v24_enc3.lrc")), (sibling.Source, sibling.Lines[0].Text, sibling.FilePath));

        // Vacío, enorme o ilegible: se pasa al siguiente candidato.
        File.WriteAllBytes(_dir.File("v24_enc3.lrc"), []);
        Assert.Equal(LyricsSource.Embedded, (await lyrics.LoadAsync(track, default)).Value!.Source);
        File.WriteAllBytes(_dir.File("v24_enc3.lrc"), new byte[LrcFormat.MaxFileBytes + 1]);
        Assert.Equal(LyricsSource.Embedded, (await lyrics.LoadAsync(track, default)).Value!.Source);
    }

    [Fact]
    public async Task Lyrics_SavingEmptyDeletesTheFile()
    {
        Track track = await Add("info_latin.wav");
        var lyrics = new LrcLyricsProvider(_dir.Sub("data"), new DirectGateway(), _repo, _events);
        Assert.Equal(ErrorCode.FileNotFound, (await lyrics.LoadAsync(track, default)).Error);
        string path = (await lyrics.SaveAsync(track, LrcFormat.Parse("[00:01.00]a"), default)).Value!;
        track = (await _repo.GetTrackAsync(track.Id, default))!;
        Assert.Equal(path, track.LyricsFilePath);
        Assert.Equal(string.Empty, (await lyrics.SaveAsync(track, LrcFormat.Parse(""), default)).Value);
        Assert.False(File.Exists(path));
        Assert.Null((await _repo.GetTrackAsync(track.Id, default))!.LyricsFilePath);
    }

    [Fact]
    public async Task Artwork_ComesFromTheTrackFile()
    {
        Track track = await Add("a.flac");
        var source = new LibraryArtworkSource(_repo, _reader);
        Assert.Equal(ErrorCode.InvalidArgument, (await source.LoadAsync(ArtworkKey.None, TrackId.None, default)).Error);
        Assert.Equal(ErrorCode.FileNotFound, (await source.LoadAsync(ArtworkKey.None, new TrackId(999), default)).Error);
        Result<ArtworkData> art = await source.LoadAsync(ArtworkKey.None, track.Id, default);
        Assert.Equal((ArtworkMimeType.Jpeg, 64, 64), (art.Value.MimeType, art.Value.Width, art.Value.Height));
        Assert.Equal(File.ReadAllBytes(Fixtures.Get("cover64.jpg")), art.Value.Buffer.AsSpan(0, art.Value.Length).ToArray());
        ArrayPool<byte>.Shared.Return(art.Value.Buffer);
    }
}
