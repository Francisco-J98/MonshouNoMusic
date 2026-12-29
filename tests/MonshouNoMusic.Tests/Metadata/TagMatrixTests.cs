using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Metadata;

/// <summary>
/// Variantes de etiquetas poco comunes. Lo esperado sale de Mutagen y FFprobe, no de la aplicación
/// (<c>tests/Differential/make_tag_matrix.py</c>).
/// </summary>
public class TagMatrixTests
{
    private static readonly JsonElement Expected =
        JsonDocument.Parse(File.ReadAllBytes(Fixtures.Get("TagMatrix", "expected.json"))).RootElement;

    private readonly BasicMetadataReader _reader = new();

    public static TheoryData<string> Files() => [.. Expected.GetProperty("files").EnumerateObject().Select(p => p.Name)];

    public static TheoryData<string> Images() => [.. Expected.GetProperty("images").EnumerateObject().Select(p => p.Name)];

    private static string Text(JsonElement tags, string name) => tags.TryGetProperty(name, out JsonElement v) ? v.GetString()! : string.Empty;

    private static int Number(JsonElement tags, string name) => tags.TryGetProperty(name, out JsonElement v) ? v.GetInt32() : 0;

    private static float Gain(JsonElement tags, string name) => tags.TryGetProperty(name, out JsonElement v) ? v.GetSingle() : float.NaN;

    private static TrackMetadata ExpectedMetadata(string file, JsonElement tags) => TrackMetadata.Empty with
    {
        Title = Text(tags, "title") is { Length: > 0 } title ? title : Path.GetFileNameWithoutExtension(file), // sin título: nombre del fichero
        Artist = Text(tags, "artist"),
        AlbumArtist = Text(tags, "albumArtist"),
        Album = Text(tags, "album"),
        Genre = Text(tags, "genre"),
        Composer = Text(tags, "composer"),
        Comment = Text(tags, "comment"),
        Lyrics = Text(tags, "lyrics").Trim(),
        Year = Number(tags, "year"),
        TrackNumber = Number(tags, "track"),
        TrackTotal = Number(tags, "tracks"),
        DiscNumber = Number(tags, "disc"),
        DiscTotal = Number(tags, "discs"),
    };

    private string? ArtHash(string path)
    {
        Result<ArtworkData> art = _reader.ReadArtwork(path, default);
        if (art.IsFailure)
        {
            return null;
        }

        string hash = Convert.ToHexStringLower(SHA256.HashData(art.Value.Buffer.AsSpan(0, art.Value.Length)));
        ArrayPool<byte>.Shared.Return(art.Value.Buffer);
        return hash;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Read_MatchesReferencePrograms(string file)
    {
        using var dir = new TempDir();
        string path = dir.File(file); // carpeta propia: sin carátulas vecinas
        File.Copy(Fixtures.Get("TagMatrix", file), path);
        JsonElement e = Expected.GetProperty("files").GetProperty(file);
        Result<MetadataReadResult> r = _reader.Read(path, default);
        Assert.True(r.IsSuccess, $"{r.Error} {r.Detail}");
        MetadataReadResult got = r.Value!;
        JsonElement tags = e.GetProperty("tags");
        Assert.Equal(ExpectedMetadata(file, tags), got.Metadata with { Lyrics = got.Metadata.Lyrics.Trim() });
        Assert.Equal(new ReplayGainInfo(Gain(tags, "trackGain"), Gain(tags, "trackPeak"), Gain(tags, "albumGain"), Gain(tags, "albumPeak")), got.ReplayGain);
        Assert.Equal(e.GetProperty("rate").GetInt32(), got.Audio.SampleRate);
        Assert.Equal(e.GetProperty("channels").GetInt32(), got.Audio.Channels);
        double tolerance = e.GetProperty("tolerance").GetDouble();
        Assert.InRange(got.Audio.Duration.TotalSeconds - e.GetProperty("seconds").GetDouble(), -tolerance, tolerance);
        Assert.True(got.Audio.BitrateKbps > 0 || got.Audio.Duration.TotalSeconds < 0.5);
        string? art = e.GetProperty("art").GetString();
        Assert.Equal(art is not null, got.HasEmbeddedArtwork);
        Assert.Equal(art, ArtHash(path));
    }

    /// <summary>Lo que no es etiqueta: tramas MPEG, PCM de un WAV o PCM decodificado de un FLAC.</summary>
    private static byte[] AudioOf(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        switch (Path.GetExtension(path))
        {
            case ".mp3":
                int start = 0;
                while (data.AsSpan(start).StartsWith("ID3"u8))
                {
                    int size = (data[start + 6] << 21) | (data[start + 7] << 14) | (data[start + 8] << 7) | data[start + 9];
                    start += 10 + size + ((data[start + 5] & 0x10) != 0 && data[start + 3] == 4 ? 10 : 0);
                }

                int end = data.AsSpan(data.Length - 128).StartsWith("TAG"u8) ? data.Length - 128 : data.Length;
                return data[start..end];
            case ".wav":
                int at = data.AsSpan().IndexOf("data"u8);
                return data[(at + 8)..(at + 8 + BitConverter.ToInt32(data, at + 4))];
            case ".flac":
                using (var decoder = new FlacDecoder())
                {
                    Assert.True(decoder.Open(File.OpenRead(path), leaveOpen: false).IsSuccess);
                    float[] pcm = new float[1 << 20];
                    int n = decoder.Read(pcm);
                    Assert.Equal(decoder.TotalFrames * decoder.Channels, n);
                    return System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan(0, n)).ToArray();
                }

            default:
                // Ogg Vorbis: los paquetes de audio son lo último; las páginas se renumeran y cambian de CRC.
                return data[^2000..];
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Edit_ChangesOnlyTheTitle(string file)
    {
        using var dir = new TempDir();
        string path = dir.File(file);
        File.Copy(Fixtures.Get("TagMatrix", file), path);
        byte[] audio = AudioOf(path);
        string? art = ArtHash(path);
        MetadataReadResult before = _reader.Read(path, default).Value!;
        var writer = new TagFileRewriter(new DirectGateway(), _reader, dir.Sub("cache"));
        Track track = TrackFactory.Make(1, path) with { Audio = before.Audio, Metadata = before.Metadata };
        TrackMetadata wanted = before.Metadata with { Title = "Otro título 漢" };

        Result<TagWriteOutcome> r = await writer.WriteAsync(track, new TagEdit(wanted, ArtworkEdit.Keep), default);
        Assert.True(r.IsSuccess, $"{r.Error} {r.Detail}");
        MetadataReadResult after = _reader.Read(path, default).Value!;
        Assert.Equal(wanted, after.Metadata);
        Assert.Equal(before.ReplayGain, after.ReplayGain);
        Assert.Equal(art, ArtHash(path));
        Assert.Equal(before.HasEmbeddedArtwork, after.HasEmbeddedArtwork);
        Assert.Equal(before.Audio with { BitrateKbps = 0 }, after.Audio with { BitrateKbps = 0 });
        if (Path.GetExtension(file) != ".ogg")
        {
            Assert.Equal(audio, AudioOf(path));
        }

        Assert.Equal(new FileInfo(path).Length, r.Value.FileSizeBytes);

        // Repetir la misma edición no cambia ni un byte: nada crece ni se duplica.
        byte[] once = File.ReadAllBytes(path);
        Assert.True((await writer.WriteAsync(track, new TagEdit(wanted, ArtworkEdit.Keep), default)).IsSuccess);
        Assert.Equal(once, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("v23_enc1.mp3")]
    [InlineData("v24_enc3.mp3")]
    public async Task Edit_KeepsFramesItDoesNotUnderstand(string file)
    {
        using var dir = new TempDir();
        string path = dir.File(file);
        File.Copy(Fixtures.Get("TagMatrix", file), path);
        MetadataReadResult before = _reader.Read(path, default).Value!;
        var writer = new TagFileRewriter(new DirectGateway(), _reader, dir.Sub("cache"));
        Track track = TrackFactory.Make(1, path) with { Audio = before.Audio };
        Assert.True((await writer.WriteAsync(track, new TagEdit(before.Metadata with { Title = "x" }, ArtworkEdit.Keep), default)).IsSuccess);
        byte[] data = File.ReadAllBytes(path);
        Assert.True(data.AsSpan().IndexOf("PRIV"u8) > 0);
        Assert.True(data.AsSpan().IndexOf("dueno\0\u0001\u0002"u8) > 0);
    }

    /// <summary>Hallado por esta matriz: al editar un MP3 con ID3v2.2 o con dos etiquetas se perdían carátula y ReplayGain.</summary>
    [Fact]
    public async Task Edit_KeepsEverythingFromOldAndRepeatedTags()
    {
        using var dir = new TempDir();
        string path = dir.File("a.mp3");
        byte[] old = File.ReadAllBytes(Fixtures.Get("TagMatrix", "v22.mp3"));
        byte[] modern = File.ReadAllBytes(Fixtures.Get("TagMatrix", "v23_enc1.mp3"));
        File.WriteAllBytes(path, [.. old.AsSpan(0, old.Length - AudioOf(Fixtures.Get("TagMatrix", "v22.mp3")).Length), .. modern]);
        MetadataReadResult before = _reader.Read(path, default).Value!;
        var writer = new TagFileRewriter(new DirectGateway(), _reader, dir.Sub("cache"));
        Track track = TrackFactory.Make(1, path) with { Audio = before.Audio };
        Assert.True((await writer.WriteAsync(track, new TagEdit(before.Metadata with { Title = "x" }, ArtworkEdit.Keep), default)).IsSuccess);
        MetadataReadResult after = _reader.Read(path, default).Value!;
        Assert.Equal(before.Metadata with { Title = "x" }, after.Metadata);
        Assert.Equal(before.ReplayGain, after.ReplayGain);
        byte[] data = File.ReadAllBytes(path);
        Assert.True(data.AsSpan().IndexOf("TENC"u8) > 0); // codificador de la v2.2
        Assert.True(data.AsSpan().IndexOf("PRIV"u8) > 0); // de la segunda etiqueta
        Assert.True(data.AsSpan().IndexOf("image/png"u8) > 0 && data.AsSpan().IndexOf("image/jpeg"u8) > 0);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Truncated_NeverThrowsNorInventsAudio(string file)
    {
        using var dir = new TempDir();
        string path = dir.File(file);
        byte[] whole = File.ReadAllBytes(Fixtures.Get("TagMatrix", file));
        TimeSpan full = _reader.Read(Fixtures.Get("TagMatrix", file), default).Value!.Audio.Duration;
        for (int length = 0; length < whole.Length; length += Math.Max(1, whole.Length / 40))
        {
            File.WriteAllBytes(path, whole.AsSpan(0, length));
            Result<MetadataReadResult> r = _reader.Read(path, default);
            if (r.IsSuccess)
            {
                Assert.True(r.Value!.Audio.Duration <= full + TimeSpan.FromSeconds(0.2), $"{length}: {r.Value.Audio.Duration}");
            }

            _ = ArtHash(path);
        }
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void ImageProbe_ReadsRealDimensions(string file)
    {
        byte[] data = File.ReadAllBytes(Fixtures.Get("TagMatrix", file));
        JsonElement size = Expected.GetProperty("images").GetProperty(file);
        ArtworkMimeType mime = ImageProbe.Detect(data, out int width, out int height);
        Assert.Equal((size[0].GetInt32(), size[1].GetInt32()), (width, height));
        Assert.Equal(Path.GetExtension(file) switch { ".png" => ArtworkMimeType.Png, ".jpg" => ArtworkMimeType.Jpeg, ".bmp" => ArtworkMimeType.Bmp, _ => ArtworkMimeType.WebP }, mime);

        // Cabeceras cortadas en cualquier punto: sin excepción y sin medidas inventadas.
        for (int n = 0; n < Math.Min(data.Length, 700); n++)
        {
            ImageProbe.Detect(data.AsSpan(0, n), out int w, out int h);
            Assert.True((w, h) == (0, 0) || (w, h) == (width, height), $"{n}: {w}x{h}");
        }
    }

    [Fact]
    public void ImageProbe_NamesAndLimits()
    {
        Assert.Equal(ArtworkMimeType.Png, ImageProbe.MimeFromName("image/png"u8));
        Assert.Equal(ArtworkMimeType.Png, ImageProbe.MimeFromName("PNG"u8));
        Assert.Equal(ArtworkMimeType.Jpeg, ImageProbe.MimeFromName("image/jpeg"u8));
        Assert.Equal(ArtworkMimeType.Jpeg, ImageProbe.MimeFromName("JPG"u8));
        Assert.Equal(ArtworkMimeType.WebP, ImageProbe.MimeFromName("image/webp"u8));
        Assert.Equal(ArtworkMimeType.Bmp, ImageProbe.MimeFromName("image/bmp"u8));
        Assert.Equal(ArtworkMimeType.Unknown, ImageProbe.MimeFromName("image/tiff"u8));
        Assert.Equal(ArtworkMimeType.Unknown, ImageProbe.Detect("no es una imagen, es solo texto largo"u8, out _, out _));
        Assert.True(ImageProbe.IsSafeToDecode(1, 1));
        Assert.True(ImageProbe.IsSafeToDecode(8000, 5000));
        Assert.False(ImageProbe.IsSafeToDecode(8000, 5001));
        Assert.True(ImageProbe.IsSafeToDecode(8192, 1));
        Assert.False(ImageProbe.IsSafeToDecode(8193, 1));
        Assert.False(ImageProbe.IsSafeToDecode(1, 8193));
        Assert.False(ImageProbe.IsSafeToDecode(0, 5));
        Assert.False(ImageProbe.IsSafeToDecode(5, 0));
        Assert.False(ImageProbe.IsSafeToDecode(-1, 5));
    }

    /// <summary>El ID3v1 del final se actualiza, truncado a 30 bytes Latin-1, para no enseñar datos viejos.</summary>
    [Fact]
    public async Task Id3v1_IsRewrittenWithTheNewValues()
    {
        using var dir = new TempDir();
        string path = dir.File("a.mp3");
        File.Copy(Fixtures.Get("TagMatrix", "v11_and_v24.mp3"), path);
        var writer = new TagFileRewriter(new DirectGateway(), _reader, dir.Sub("cache"));
        MetadataReadResult before = _reader.Read(path, default).Value!;
        TrackMetadata m = TrackMetadata.Empty with
        {
            Title = "Ñandú " + new string('a', 40), Artist = "日本", Album = "Obra", Year = 1984, Comment = "hola", TrackNumber = 12, Genre = "jazz",
        };
        Track track = TrackFactory.Make(1, path) with { Audio = before.Audio };
        Assert.True((await writer.WriteAsync(track, new TagEdit(m, ArtworkEdit.Keep), default)).IsSuccess);
        byte[] v1 = File.ReadAllBytes(path)[^128..];
        static string Field(byte[] tag, int at, int n) => Encoding.Latin1.GetString(tag, at, n).TrimEnd('\0');
        Assert.Equal("TAG", Field(v1, 0, 3));
        Assert.Equal("Ñandú " + new string('a', 24), Field(v1, 3, 30));
        Assert.Equal("??", Field(v1, 33, 30));
        Assert.Equal("Obra", Field(v1, 63, 30));
        Assert.Equal("1984", Field(v1, 93, 4));
        Assert.Equal("hola", Field(v1, 97, 28));
        Assert.Equal((0, 12, 8), (v1[125], v1[126], v1[127]));

        Assert.True((await writer.WriteAsync(track, new TagEdit(m with { Genre = "Inventado", Year = 0, TrackNumber = 300 }, ArtworkEdit.Keep), default)).IsSuccess);
        v1 = File.ReadAllBytes(path)[^128..];
        Assert.Equal("", Field(v1, 93, 4));
        Assert.Equal((0, 255), (v1[126], v1[127]));
    }

    public static TheoryData<string, string, string> Values() => new()
    {
        { "GENRE", "(17)", "Rock" }, { "GENRE", "17", "Rock" }, { "GENRE", "(0)", "Blues" }, { "GENRE", "(4)Mío", "Mío" }, { "GENRE", "999", "999" },
        { "GENRE", "()", "()" }, { "GENRE", "(x)", "(x)" }, { "GENRE", "1980", "1980" },
        { "DATE", "1999-12-31", "1999" }, { "DATE", "999", "0" }, { "DATE", "3000", "0" }, { "DATE", "1000", "1000" }, { "DATE", "2999", "2999" }, { "DATE", "hoy", "0" },
        { "TRACKNUMBER", "3/12", "3/12" }, { "TRACKNUMBER", " 7 ", "7/0" }, { "TRACKNUMBER", "/9", "0/9" }, { "TRACKNUMBER", "a", "0/0" }, { "TRACKNUMBER", "99999999999", "0/0" },
        { "DISCNUMBER", "2/3", "2/3" },
        { "REPLAYGAIN_TRACK_GAIN", " -6.5 DB", "-6.5" }, { "REPLAYGAIN_TRACK_GAIN", "+3", "3" }, { "REPLAYGAIN_TRACK_GAIN", "mucho", "NaN" }, { "REPLAYGAIN_TRACK_GAIN", "1e99", "NaN" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Accumulator_NormalisesValues(string key, string value, string expected)
    {
        var t = new TagAccumulator();
        t.Set(key.ToLowerInvariant(), value);
        string got = key switch
        {
            "GENRE" => t.Genre,
            "DATE" => t.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "TRACKNUMBER" => $"{t.TrackNumber}/{t.TrackTotal}",
            "DISCNUMBER" => $"{t.DiscNumber}/{t.DiscTotal}",
            _ => t.TrackGain.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        Assert.Equal(expected, got);
    }

    [Fact]
    public void Accumulator_RepeatedFieldsAndLimits()
    {
        var t = new TagAccumulator();
        t.Set("TITLE", "uno");
        t.Set("TITLE", "dos");
        t.Set("ARTIST", "Ana");
        t.Set("ARTIST", "ana"); // repetido con otra caja
        t.Set("ARTIST", "Luis");
        t.Set("DATE", "2001");
        t.Set("ORIGINALDATE", "1990");
        t.Set("ALBUM", "");
        t.Set("ALBUM", "\0\u0001");
        t.Set(new string('k', 65), "nada");
        Assert.Equal(("uno", "Ana; Luis", 2001, ""), (t.Title, t.Artist, t.Year, t.Album));

        t.Set("GENRE", new string('g', 1_000_000));
        t.Set("COMMENT", "a\nb" + new string('c', 1_000_000));
        t.Set("LYRICS", "a\nb" + new string('l', 3_000_000));
        Assert.Equal(MetadataSanitizer.MaxFieldLength, t.Genre.Length);
        Assert.Equal(MetadataSanitizer.MaxFieldLength * 8, t.Comment.Length);
        Assert.Equal(MetadataSanitizer.MaxLyricsLength, t.Lyrics.Length);
        Assert.StartsWith("a\nb", t.Comment);
        Assert.StartsWith("a\nb", t.Lyrics);

        Assert.Equal(TimeSpan.Zero, TagAccumulator.ToDuration(double.NaN));
        Assert.Equal(TimeSpan.Zero, TagAccumulator.ToDuration(-1));
        Assert.Equal(TimeSpan.Zero, TagAccumulator.ToDuration(30 * 24 * 3600 + 1));
        Assert.Equal(TimeSpan.FromDays(30), TagAccumulator.ToDuration(30 * 24 * 3600));
    }
}
