using System.Reflection;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Metadata;

public class MetadataReaderTests
{
    private readonly BasicMetadataReader _reader = new();

    [Fact]
    public void Mp3_Id3v24_FieldsAndDuration()
    {
        var r = _reader.Read(Fixtures.Get("Library", "Album", "01.mp3"), default);
        Assert.True(r.IsSuccess);
        TrackMetadata m = r.Value!.Metadata;
        Assert.Equal("Seno MP3", m.Title);
        Assert.Equal("Artista A", m.Artist);
        Assert.Equal("Prueba", m.Album);
        Assert.Equal(2024, m.Year);
        Assert.Equal(1, m.TrackNumber);
        Assert.Equal(4, m.TrackTotal);
        Assert.Equal("Rock", m.Genre);
        Assert.Equal(AudioFormat.Mp3, r.Value.Audio.Format);
        Assert.InRange(r.Value.Audio.Duration.TotalSeconds, 5.9, 6.15);
    }

    [Fact]
    public void Ogg_ReplayGainAndTrack()
    {
        var r = _reader.Read(Fixtures.Get("Library", "Album", "02.ogg"), default);
        Assert.True(r.IsSuccess);
        Assert.Equal(-3.5f, r.Value!.ReplayGain.TrackGainDb);
        Assert.Equal(2, r.Value.Metadata.TrackNumber);
    }

    [Fact]
    public void FlacAndWav_Fields()
    {
        var f = _reader.Read(Fixtures.Get("Library", "Album", "03.flac"), default);
        Assert.Equal("Seno FLAC", f.Value!.Metadata.Title);
        Assert.Equal(AudioFormat.Flac, f.Value.Audio.Format);
        var w = _reader.Read(Fixtures.Get("Library", "Album", "04.wav"), default);
        Assert.Equal("Seno WAV", w.Value!.Metadata.Title);
        Assert.InRange(w.Value.Audio.Duration.TotalSeconds, 3.99, 4.01);
    }

    [Fact]
    public void DamagedFiles_FailGracefully()
    {
        using var dir = new TempDir();
        string trunc = dir.File("trunc.flac");
        File.WriteAllBytes(trunc, File.ReadAllBytes(Fixtures.Get("Library", "Album", "03.flac"))[..30]);
        Assert.True(_reader.Read(trunc, default).IsFailure);
        Assert.True(_reader.Read(Fixtures.Get("Library", "Album", "corrupto.mp3"), default).IsFailure);
        Assert.True(_reader.Read(dir.File("no-existe.mp3"), default).IsFailure);
        Assert.True(_reader.ReadArtwork(dir.File("no-existe.mp3"), default).IsFailure);
    }

    [Fact]
    public void FolderArtwork_CoverJpg()
    {
        using var dir = new TempDir();
        string wav = dir.File("04.wav");
        File.Copy(Fixtures.Get("Library", "Album", "04.wav"), wav);
        Assert.True(_reader.ReadArtwork(wav, default).IsFailure);
        File.Copy(Fixtures.Get("cover300.jpg"), dir.File("cover.jpg"));
        var art = _reader.ReadArtwork(wav, default);
        Assert.True(art.IsSuccess);
        Assert.Equal(300, art.Value.Width);
    }
}

public class TagWriterTests
{
    public static TheoryData<string, bool> Cases => new()
    {
        { "01.mp3", true }, { "02.ogg", true }, { "03.flac", true }, { "04.wav", true },
        { "01.mp3", false }, { "02.ogg", false }, { "03.flac", false }, { "04.wav", false },
    };

    private static float[] DecodeFlac(string path)
    {
        using var dec = new FlacDecoder();
        Assert.True(dec.Open(File.OpenRead(path), leaveOpen: false).IsSuccess);
        var all = new List<float>();
        float[] buf = new float[8192];
        int n;
        while ((n = dec.Read(buf)) > 0)
        {
            all.AddRange(buf.AsSpan(0, n).ToArray());
        }

        return [.. all];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task WriteReadRoundTrip_PreservesAudio(string file, bool inPlace)
    {
        using var dir = new TempDir();
        var reader = new BasicMetadataReader();
        var gw = new DirectGateway(inPlace);
        var rw = new TagFileRewriter(gw, reader, dir.Sub("cache"));
        string path = dir.File(file);
        File.Copy(Fixtures.Get("Library", "Album", file), path);
        float[]? pcm = file.EndsWith(".flac", StringComparison.Ordinal) ? DecodeFlac(path) : null;
        MetadataReadResult before = reader.Read(path, default).Value!;
        var track = new Track { Id = new TrackId(1), Location = StorageLocation.FromPath(path), Metadata = before.Metadata, Audio = before.Audio };
        byte[] cover = File.ReadAllBytes(Fixtures.Get("cover64.jpg"));
        TrackMetadata meta = before.Metadata with
        {
            Title = "Título ñ 漢字 🎵", Artist = "Artista X", AlbumArtist = "AA", Album = "Álbum", Genre = "Jazz",
            Year = 2021, TrackNumber = 3, TrackTotal = 12, DiscNumber = 1, DiscTotal = 2, Comment = "comentario", Lyrics = "línea 1\nlínea 2",
        };

        var r = await rw.WriteAsync(track, new TagEdit(meta, ArtworkEdit.Replace(cover, ArtworkMimeType.Jpeg, 64, 64)), default);
        Assert.True(r.IsSuccess, $"{r.Error} {r.Detail}");
        MetadataReadResult after = reader.Read(path, default).Value!;
        TrackMetadata m = after.Metadata;
        Assert.Equal(meta.Title, m.Title);
        Assert.Equal("Artista X", m.Artist);
        Assert.Equal("Álbum", m.Album);
        Assert.Equal(2021, m.Year);
        Assert.Equal(3, m.TrackNumber);
        Assert.Equal("Jazz", m.Genre);
        Assert.True(after.HasEmbeddedArtwork);
        if (file != "04.wav")
        {
            Assert.Equal("AA", m.AlbumArtist);
            Assert.Equal(12, m.TrackTotal);
            Assert.Equal(meta.Lyrics, m.Lyrics);
        }

        Assert.InRange((after.Audio.Duration - before.Audio.Duration).TotalSeconds, -0.05, 0.05);
        var art = reader.ReadArtwork(path, default);
        Assert.True(art.IsSuccess);
        Assert.Equal(cover.Length, art.Value.Length);
        if (pcm is not null)
        {
            Assert.Equal(pcm, DecodeFlac(path)); // audio intacto bit a bit
        }

        // Segunda edición: quitar carátula y vaciar campos.
        var r2 = await rw.WriteAsync(track with { Audio = after.Audio }, new TagEdit(meta with { Album = "", Lyrics = "", Year = 0 }, ArtworkEdit.Remove), default);
        Assert.True(r2.IsSuccess, $"{r2.Error} {r2.Detail}");
        MetadataReadResult again = reader.Read(path, default).Value!;
        Assert.False(again.HasEmbeddedArtwork);
        Assert.Equal("", again.Metadata.Album);
        Assert.Equal(meta.Title, again.Metadata.Title);
        if (pcm is not null)
        {
            Assert.Equal(pcm, DecodeFlac(path));
        }

        Assert.Empty(Directory.GetFiles(dir.Path, "*.mp-tmp"));
        Assert.Empty(Directory.Exists(dir.File("cache/tagwrite")) ? Directory.GetFiles(dir.File("cache/tagwrite")) : []);
    }

    [Fact]
    public async Task CorruptInput_IsRejectedAndLeftUntouched()
    {
        using var dir = new TempDir();
        var reader = new BasicMetadataReader();
        var rw = new TagFileRewriter(new DirectGateway(), reader, dir.Sub("cache"));
        string bad = dir.File("bad.flac");
        byte[] bytes = File.ReadAllBytes(Fixtures.Get("Library", "Album", "03.flac"));
        bytes[5] = bytes[6] = bytes[7] = 0xFF;
        File.WriteAllBytes(bad, bytes);
        var t = new Track { Id = new TrackId(1), Location = StorageLocation.FromPath(bad), Metadata = TrackMetadata.Empty };
        var r = await rw.WriteAsync(t, new TagEdit(TrackMetadata.Empty with { Title = "x" }, ArtworkEdit.Keep), default);
        Assert.True(r.IsFailure);
        Assert.Equal(bytes, File.ReadAllBytes(bad));

        var missing = await rw.WriteAsync(t with { Location = StorageLocation.FromPath(dir.File("nada.mp3")) }, new TagEdit(TrackMetadata.Empty with { Title = "x" }, ArtworkEdit.Keep), default);
        Assert.True(missing.IsFailure);
    }

    [Fact]
    public async Task ScopedOverwrite_VerificationFailure_RestoresOriginal()
    {
        using var dir = new TempDir();
        var reader = new BasicMetadataReader();
        var rw = new TagFileRewriter(new SabotageGateway(), reader, dir.Sub("cache"));
        string path = dir.File("03.flac");
        File.Copy(Fixtures.Get("Library", "Album", "03.flac"), path);
        byte[] original = File.ReadAllBytes(path);
        MetadataReadResult before = reader.Read(path, default).Value!;
        var t = new Track { Id = new TrackId(1), Location = StorageLocation.FromPath(path), Metadata = before.Metadata, Audio = before.Audio };
        var r = await rw.WriteAsync(t, new TagEdit(before.Metadata with { Title = "nuevo" }, ArtworkEdit.Keep), default);
        Assert.True(r.IsFailure);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task InterruptedOverwrite_IsRecoveredOnStartup()
    {
        using var dir = new TempDir();
        var reader = new BasicMetadataReader();
        string scratch = dir.Sub("cache/tagwrite");
        string path = dir.File("03.flac");
        File.Copy(Fixtures.Get("Library", "Album", "03.flac"), path);
        byte[] original = File.ReadAllBytes(path);
        string backup = Path.Join(scratch, "abc.bak");
        File.Copy(path, backup);
        Type journal = typeof(TagFileRewriter).Assembly.GetType("MonshouNoMusic.Metadata.Writing.OverwriteJournal")!;
        journal.GetMethod("WriteJournal", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [Path.Join(scratch, "abc.journal"), StorageLocation.FromPath(path), backup, original.Length + 500L, (long)original.Length]);
        File.WriteAllBytes(path, original[..(original.Length / 2)]); // corte de batería a mitad de escritura
        File.WriteAllBytes(Path.Join(scratch, "huerfano.flac"), [1, 2, 3]);

        var rw = new TagFileRewriter(new DirectGateway(false), reader, dir.File("cache"));
        Assert.Equal(1, await rw.RecoverInterruptedAsync(default));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    /// <summary>Simula un ContentResolver que trunca el fichero (escritura incompleta).</summary>
    private sealed class SabotageGateway : IPlatformFileGateway
    {
        public bool CanReplaceInPlace(in StorageLocation location) => false;

        public Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken)
        {
            byte[] data = File.ReadAllBytes(preparedFilePath);
            if (preparedFilePath.EndsWith(".bak", StringComparison.Ordinal))
            {
                File.WriteAllBytes(location.FilePath, data); // la restauración sí funciona
            }
            else
            {
                File.WriteAllBytes(location.FilePath, data[..(data.Length / 3)]);
            }

            return Task.FromResult(Result.Ok);
        }

        public Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken) => Task.FromResult(Result.Ok);

        public Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void NotifyMediaChanged(string oldPath, string? newPath)
        {
        }
    }
}

public class MetadataSanitizerTests
{
    [Fact]
    public void Validate_RejectsOutOfRange()
    {
        Assert.True(MetadataSanitizer.Validate(TrackMetadata.Empty with { Year = 2024, TrackNumber = 3, TrackTotal = 10 }).IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, MetadataSanitizer.Validate(TrackMetadata.Empty with { Year = 99999 }).Error);
        Assert.Equal(ErrorCode.InvalidArgument, MetadataSanitizer.Validate(TrackMetadata.Empty with { TrackNumber = 5, TrackTotal = 3 }).Error);
        Assert.Equal(ErrorCode.InvalidArgument, MetadataSanitizer.Validate(TrackMetadata.Empty with { DiscNumber = -1 }).Error);
    }

    [Fact]
    public void Sanitize_StripsControlsAndClamps()
    {
        TrackMetadata s = MetadataSanitizer.Sanitize(TrackMetadata.Empty with
        {
            Title = "  a\u0000b\u0007\nc  ",
            Artist = new string('x', 5000),
            Lyrics = "l1\r\nl2",
            Year = 50,
            TrackNumber = 100_000,
        });
        Assert.DoesNotContain('\0', s.Title);
        Assert.DoesNotContain('\n', s.Title);
        Assert.Equal(MetadataSanitizer.MaxFieldLength, s.Artist.Length);
        Assert.Equal("l1\nl2", s.Lyrics);
        Assert.Equal(0, s.Year);
        Assert.Equal(MetadataSanitizer.MaxTrackNumber, s.TrackNumber);
    }
}

public class WavPaddingTests
{
    private static async Task<Result<TagWriteOutcome>> WriteTitle(TempDir dir, string path)
    {
        var reader = new BasicMetadataReader();
        var writer = new TagFileRewriter(new DirectGateway(), reader, dir.Sub("cache"));
        MetadataReadResult before = reader.Read(path, default).Value!;
        Track track = TrackFactory.Make(1, path) with { Audio = before.Audio };
        return await writer.WriteAsync(track, new TagEdit(before.Metadata with { Title = "Nuevo" }, ArtworkEdit.Keep), default);
    }

    /// <summary>
    /// Hallado por el fuzzer: muchos programas rellenan el final del WAV con ceros. Cada 8 ceros parecían un chunk
    /// vacío, las etiquetas nuevas quedaban fuera del alcance del lector y la edición fallaba.
    /// </summary>
    [Theory]
    [InlineData(5_000)]
    [InlineData(100_000)]
    public async Task ZeroPaddedWav_CanBeEdited(int zeros)
    {
        using var dir = new TempDir();
        string path = dir.File("a.wav");
        byte[] wav = File.ReadAllBytes(Fixtures.Get("Library", "Album", "04.wav"));
        File.WriteAllBytes(path, [.. wav, .. new byte[zeros]]);
        Result<TagWriteOutcome> r = await WriteTitle(dir, path);
        Assert.True(r.IsSuccess, r.Detail);
        Assert.Equal("Nuevo", new BasicMetadataReader().Read(path, default).Value!.Metadata.Title);
    }

    [Fact]
    public async Task TooManyChunks_AreRejectedWithoutTouchingTheFile()
    {
        using var dir = new TempDir();
        string path = dir.File("a.wav");
        byte[] wav = File.ReadAllBytes(Fixtures.Get("Library", "Album", "04.wav"));
        byte[] junk = [.. Enumerable.Repeat("junk\0\0\0\0"u8.ToArray(), 5000).SelectMany(b => b)];
        File.WriteAllBytes(path, [.. wav, .. junk]);
        byte[] before = File.ReadAllBytes(path);
        Result<TagWriteOutcome> r = await WriteTitle(dir, path);
        Assert.Equal(ErrorCode.NotSupported, r.Error);
        Assert.Equal(before, File.ReadAllBytes(path));
    }
}

public class LrcTests
{
    /// <summary>Hallado por el fuzzer: guardar y volver a leer una letra perdía marcas o texto.</summary>
    [Fact]
    public void SpacesBetweenStampsAndBracketedLyrics_AreKept()
    {
        LyricsDocument doc = LrcFormat.Parse("[00:01.00] [00:05.00]Hola\n[00:03.00][Coro: todos] Eh");
        Assert.Equal([1.0, 3.0, 5.0], doc.Lines.Select(l => l.TimeSeconds));
        Assert.Equal(["Hola", "[Coro: todos] Eh", "Hola"], doc.Lines.Select(l => l.Text));
        Assert.Equal(LrcFormat.Serialize(doc), LrcFormat.Serialize(LrcFormat.Parse(LrcFormat.Serialize(doc))));
        Assert.Equal("[Coro: todos]", Assert.Single(LrcFormat.Parse("[au:Yo]\n[Coro: todos]").Lines).Text);
    }

    [Fact]
    public void Parse_TagsOffsetOrderAndWordTimestamps()
    {
        LyricsDocument doc = LrcFormat.Parse("[ti:Song]\n[ar:Art]\n[offset:500]\n[00:10.50][01:00.00]Coro\n[00:05.00]Inicio <00:05.50>pal<00:06.00>abra\n[Chorus]\n\n[00:20.123]Tres\n[xx:yy]nope");
        Assert.True(doc.IsSynchronized);
        Assert.Equal(4, doc.Lines.Count);
        Assert.Equal("Song", doc.Title);
        Assert.Equal("Art", doc.Artist);
        Assert.Equal(4.5, doc.Lines[0].TimeSeconds, 6);
        Assert.Equal("Inicio palabra", doc.Lines[0].Text);
        Assert.Equal(10.0, doc.Lines[1].TimeSeconds, 6);
        Assert.Equal(19.623, doc.Lines[2].TimeSeconds, 6);
        Assert.Equal(-1, doc.FindLineIndex(0));
        Assert.Equal(1, doc.FindLineIndex(12));
        Assert.Equal(3, doc.FindLineIndex(1000));
        LyricsDocument round = LrcFormat.Parse(LrcFormat.Serialize(doc));
        Assert.Equal(4, round.Lines.Count);
        Assert.Equal(doc.Lines[3].TimeSeconds, round.Lines[3].TimeSeconds, 2);
    }

    [Fact]
    public void PlainTextAndEncodings()
    {
        LyricsDocument plain = LrcFormat.Parse("Linea uno\nLinea dos");
        Assert.False(plain.IsSynchronized);
        Assert.Equal(2, plain.Lines.Count);
        Assert.Equal("été", LrcFormat.Decode([0xE9, 0x74, 0xE9]));
        Assert.Equal("ñ", LrcFormat.Decode([0xEF, 0xBB, 0xBF, 0xC3, 0xB1]));
        Assert.True(LrcFormat.TryParseTimestamp("01:02.50", out double s));
        Assert.Equal(62.5, s, 6);
        Assert.False(LrcFormat.TryParseTimestamp("aa:bb", out _));
    }

    [Fact]
    public void FindLineIndex_IsZeroAlloc()
    {
        LyricsDocument doc = LrcFormat.Parse(string.Join('\n', Enumerable.Range(0, 500).Select(i => $"[{i / 60:00}:{i % 60:00}.00]L{i}")));
        double t = 0;
        long bytes = Alloc.Measure(() => { t = (t + 1.7) % 520; _ = doc.FindLineIndex(t); }, 10_000);
        Assert.Equal(0, bytes);
    }
}

public class ArtworkCropMathTests
{
    [Fact]
    public void FitZoomPanRotateClamp()
    {
        CropRegion c = ArtworkCropMath.FitSquare(800, 600);
        Assert.Equal(new CropRegion(100, 0, 600), c);
        CropRegion z = ArtworkCropMath.Zoom(c, 2, 0.5f, 0.5f, 800, 600);
        Assert.Equal(300, z.Size);
        Assert.Equal(250, z.X);
        Assert.Equal(150, z.Y);
        CropRegion p = ArtworkCropMath.Pan(z, 10000, -10000, 800, 600);
        Assert.Equal(500, p.X);
        Assert.Equal(0, p.Y);
        CropRegion r = ArtworkCropMath.RotateClockwise(new CropRegion(10, 20, 100), 800, 600);
        Assert.Equal(new CropRegion(480, 10, 100), r);
        Assert.Equal(new CropRegion(10, 20, 100), ArtworkCropMath.RotateCounterClockwise(r, 600, 800));
        Assert.Equal(64, ArtworkCropMath.Zoom(c, 1000, 0, 0, 800, 600).Size);
        Assert.Equal(600, ArtworkCropMath.Clamp(new CropRegion(float.NaN, 5, 1e9f), 800, 600).Size);
    }
}
