using System.Buffers.Binary;
using System.Text;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.Storage.Settings;
using MonshouNoMusic.Tests.Support;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Tests.Security;

/// <summary>
/// Fuzzing determinista (semillas fijas, reproducible en CI): entradas aleatorias, truncadas y
/// mutadas contra todos los parsers que leen datos externos. Requisito: ninguna excepción no
/// controlada, ningún bucle infinito, memoria acotada.
/// </summary>
public class FuzzTests
{
    private const int Iterations = 300;

    private static byte[] Mutate(byte[] src, Random rng)
    {
        byte[] b = (byte[])src.Clone();
        switch (rng.Next(4))
        {
            case 0: // bytes aleatorios
                for (int i = 0, n = rng.Next(1, 16); i < n; i++)
                {
                    b[rng.Next(b.Length)] = (byte)rng.Next(256);
                }

                return b;
            case 1: // truncado
                return b[..rng.Next(b.Length)];
            case 2: // bloque de 0xFF (tamaños declarados enormes)
                int at = rng.Next(Math.Max(1, Math.Min(b.Length, 4096)));
                for (int i = at; i < Math.Min(b.Length, at + rng.Next(1, 8)); i++)
                {
                    b[i] = 0xFF;
                }

                return b;
            default: // bit flips en la cabecera
                for (int i = 0, n = rng.Next(1, 8); i < n; i++)
                {
                    int p = rng.Next(Math.Min(b.Length, 512));
                    b[p] ^= (byte)(1 << rng.Next(8));
                }

                return b;
        }
    }

    private static void WithinTime(Action action, int seconds = 30)
    {
        var t = Task.Run(action);
        Assert.True(t.Wait(TimeSpan.FromSeconds(seconds)), "posible bucle infinito");
        if (t.IsFaulted)
        {
            throw t.Exception!.InnerException!;
        }
    }

    [Theory]
    [InlineData("s16")]
    [InlineData("s24")]
    [InlineData("c6")]
    [InlineData("s16_noseek")]
    public void FlacDecoder_SurvivesMutations(string name)
    {
        byte[] original = File.ReadAllBytes(Fixtures.Flac(name + ".flac"));
        WithinTime(() =>
        {
            var rng = new Random(name.GetHashCode(StringComparison.Ordinal) ^ 1234);
            float[] buf = new float[4096 * 8];
            for (int it = 0; it < Iterations; it++)
            {
                byte[] data = Mutate(original, rng);
                using var dec = new FlacDecoder();
                if (dec.Open(new MemoryStream(data), leaveOpen: false).IsFailure)
                {
                    Assert.True(dec.Read(buf) <= 0);
                    continue;
                }

                long budget = (dec.TotalFrames + 1_000_000) * Math.Max(1, dec.Channels);
                long total = 0;
                int n;
                int calls = 0;
                while ((n = dec.Read(buf)) > 0 && total < budget && calls++ < 100_000)
                {
                    total += n;
                    Assert.All(buf.AsSpan(0, n).ToArray(), s => Assert.True(float.IsFinite(s) && s is >= -1.0001f and <= 1.0001f));
                }

                Assert.True(calls < 100_000);
                if (dec.TotalFrames > 0)
                {
                    dec.SeekToFrame(rng.NextInt64(dec.TotalFrames));
                    dec.Read(buf);
                }
            }
        }, 120);
    }

    [Fact]
    public void FlacDecoder_RandomGarbage()
    {
        var rng = new Random(99);
        float[] buf = new float[8192];
        WithinTime(() =>
        {
            for (int i = 0; i < 2000; i++)
            {
                byte[] junk = new byte[rng.Next(0, 4096)];
                rng.NextBytes(junk);
                if (i % 2 == 0 && junk.Length >= 4)
                {
                    "fLaC"u8.CopyTo(junk);
                }

                using var dec = new FlacDecoder();
                if (dec.Open(new MemoryStream(junk), false).IsSuccess)
                {
                    for (int k = 0; k < 64 && dec.Read(buf) > 0; k++)
                    {
                    }
                }
            }
        });
    }

    [Fact]
    public void MetadataReader_SurvivesMutationsOfEveryFixture()
    {
        using var dir = new TempDir();
        var reader = new BasicMetadataReader();
        var rng = new Random(4242);
        string[] files = ["01.mp3", "02.ogg", "03.flac", "04.wav"];
        WithinTime(() =>
        {
            foreach (string f in files)
            {
                byte[] original = File.ReadAllBytes(Fixtures.Get("Library", "Album", f));
                string path = dir.File("fuzz" + Path.GetExtension(f));
                for (int it = 0; it < Iterations; it++)
                {
                    File.WriteAllBytes(path, Mutate(original, rng));
                    var r = reader.Read(path, default);
                    if (r.IsSuccess)
                    {
                        Assert.True(r.Value!.Audio.Duration >= TimeSpan.Zero);
                        Assert.True(r.Value.Metadata.Title.Length <= 64 * 1024);
                    }

                    var art = reader.ReadArtwork(path, default);
                    if (art.IsSuccess)
                    {
                        System.Buffers.ArrayPool<byte>.Shared.Return(art.Value.Buffer);
                    }
                }
            }
        }, 120);
    }

    [Fact]
    public void Id3_HugeDeclaredSizes_AreBounded()
    {
        using var dir = new TempDir();
        var reader = new BasicMetadataReader();
        byte[] mp3 = File.ReadAllBytes(Fixtures.Get("Library", "Album", "01.mp3"));

        // Cabecera ID3 que declara 256 MB (syncsafe 0x7F7F7F7F) en un fichero de pocos KB.
        byte[] a = (byte[])mp3.Clone();
        a[6] = a[7] = a[8] = a[9] = 0x7F;
        File.WriteAllBytes(dir.File("a.mp3"), a);

        // Primer frame con tamaño enorme (APIC de 2 GB declarado).
        byte[] b = new byte[10 + 10 + 32];
        "ID3"u8.CopyTo(b);
        b[3] = 4;
        b[9] = 42; // 42 bytes de tag
        "APIC"u8.CopyTo(b.AsSpan(10));
        b[14] = b[15] = b[16] = b[17] = 0x7F;
        File.WriteAllBytes(dir.File("b.mp3"), [.. b, .. mp3]);

        // FLAC con bloque PICTURE que declara 16 MB.
        byte[] flac = File.ReadAllBytes(Fixtures.Get("Library", "Album", "03.flac"));
        byte[] c = [.. "fLaC"u8, .. flac.AsSpan(4, 38).ToArray(), 0x06, 0xFF, 0xFF, 0xFF, 1, 2, 3, 4];
        c[4] &= 0x7F; // STREAMINFO ya no es el último bloque
        File.WriteAllBytes(dir.File("c.flac"), c);

        long before = GC.GetTotalAllocatedBytes(true);
        foreach (string f in new[] { "a.mp3", "b.mp3", "c.flac" })
        {
            WithinTime(() =>
            {
                _ = reader.Read(dir.File(f), default);
                var art = reader.ReadArtwork(dir.File(f), default);
                Assert.True(art.IsFailure || art.Value.Length < 1_000_000);
            });
        }

        Assert.True(GC.GetTotalAllocatedBytes(true) - before < 64L << 20, "un tamaño declarado no debe provocar reservas gigantes");
    }

    [Fact]
    public void TextParsers_RandomInput()
    {
        var rng = new Random(77);
        const string alphabet = "[]:.0123456789<>{}\",:\\/#EXTINF ñ漢\n\r\t\0abcxyz-+*'";
        WithinTime(() =>
        {
            for (int i = 0; i < 3000; i++)
            {
                var sb = new StringBuilder();
                for (int k = 0, n = rng.Next(0, 400); k < n; k++)
                {
                    sb.Append(alphabet[rng.Next(alphabet.Length)]);
                }

                string s = sb.ToString();
                LyricsDocument doc = LrcFormat.Parse(s);
                _ = doc.FindLineIndex(rng.NextDouble() * 1000);
                _ = LrcFormat.Serialize(doc);
                byte[] raw = new byte[rng.Next(0, 300)];
                rng.NextBytes(raw);
                _ = LrcFormat.Decode(raw);
                _ = LrcFormat.TryParseTimestamp(s.AsSpan(0, Math.Min(12, s.Length)), out _);
                _ = SmartPlaylistJson.Deserialize(s);
                _ = SmartPlaylistJson.Deserialize("{\"rules\":[" + s + "]}");
                _ = SessionStore.Parse(raw);
                _ = AudioFormatSniffer.Detect(raw, out _);
                _ = AudioFormatSniffer.TryGetId3v2Length(raw, out _);
                _ = SqliteLibraryRepository.BuildFtsMatch(s);
            }
        });
    }

    [Fact]
    public void SmartPlaylistJson_MutatedValidDocuments()
    {
        var def = new SmartPlaylistDefinition
        {
            MatchMode = SmartMatchMode.Any,
            Rules = [new SmartPlaylistRule(TrackField.Genre, SmartRuleOperator.Equals, "rock"), new SmartPlaylistRule(TrackField.Year, SmartRuleOperator.GreaterThan, "1990")],
            Limit = 25,
        };
        byte[] json = Encoding.UTF8.GetBytes(SmartPlaylistJson.Serialize(def));
        var rng = new Random(5);
        for (int i = 0; i < 3000; i++)
        {
            var r = SmartPlaylistJson.Deserialize(Encoding.UTF8.GetString(Mutate(json, rng)));
            if (r.IsSuccess)
            {
                Assert.NotNull(r.Value!.Rules);
                Assert.True(r.Value.Limit >= 0);
            }
        }
    }

    [Fact]
    public async Task SettingsStore_MutatedJson()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        await store.SaveAsync(store.Current, default);
        byte[] json = File.ReadAllBytes(store.FilePath);
        var rng = new Random(11);
        for (int i = 0; i < 400; i++)
        {
            File.WriteAllBytes(store.FilePath, Mutate(json, rng));
            await store.LoadAsync(default);
            var a = store.Current.Audio;
            Assert.InRange(a.CrossfadeSeconds, 0, 12);
            Assert.InRange(a.VolumeLinear, 0, 1);
            for (int b = 0; b < 10; b++)
            {
                Assert.True(float.IsFinite(a.Equalizer.Gains[b]));
            }
        }
    }

    [Fact]
    public async Task M3uImport_RandomFiles()
    {
        using var dir = new TempDir();
        await using var repo = new SqliteLibraryRepository(dir.File("lib.db"));
        await repo.InitializeAsync(default);
        await repo.UpsertTracksAsync([TrackFactory.Make(1, "/music/a.mp3")], default);
        var pl = new SqlitePlaylistRepository(repo, new AppEventHub());
        var interop = new M3u8PlaylistInterop(repo, pl);
        var rng = new Random(3);
        string path = dir.File("x.m3u8");
        for (int i = 0; i < 150; i++)
        {
            byte[] raw = new byte[rng.Next(0, 2000)];
            rng.NextBytes(raw);
            if (i % 3 == 0)
            {
                raw = Encoding.UTF8.GetBytes("#EXTM3U\n#EXTINF:-1," + new string('x', rng.Next(5000)) + "\n../../../../../../etc/passwd\nfile:///%00%2e%2e/a.mp3\n" + Encoding.Latin1.GetString(raw));
            }

            File.WriteAllBytes(path, raw);
            var r = await interop.ImportM3u8Async(path, null, default);
            if (r.IsSuccess)
            {
                Assert.True(r.Value!.MatchedEntries <= r.Value.TotalEntries);
            }
        }
    }

    [Fact]
    public void SessionStore_HugeDeclaredQueue_IsRejected()
    {
        using var dir = new TempDir();
        string sp = SessionStore.PathIn(dir.Path);
        SessionStore.Save(sp, new PlaybackSession([new TrackId(1), new TrackId(2)], 0, 0, RepeatMode.Off, ShuffleMode.Off));
        byte[] raw = File.ReadAllBytes(sp);
        // Sobrescribe cualquier entero de 32 bits con int.MaxValue: el lector no debe reservar 8 GB.
        for (int off = 0; off + 4 <= raw.Length; off++)
        {
            byte[] m = (byte[])raw.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(off), int.MaxValue);
            PlaybackSession? s = SessionStore.Parse(m);
            Assert.True(s is null || s.Queue.Length <= 2);
        }
    }
}
