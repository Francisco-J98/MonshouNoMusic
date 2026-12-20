using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Tests.Support;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Gestures;
using MonshouNoMusic.UI.Layout;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;

namespace MonshouNoMusic.Tests.UI;

public class ColorAndThemeTests
{
    [Fact]
    public void ColorMath_PackContrastHex()
    {
        Assert.Equal(0x123456FFu, ColorMath.Pack(0x12, 0x34, 0x56));
        Assert.Equal(21.0, ColorMath.ContrastRatio(0x000000FF, 0xFFFFFFFF), 2);
        Assert.Equal(0xFFFFFFFFu, ColorMath.OnColor(0x000000FF));
        Assert.NotEqual(0xFFFFFFFFu, ColorMath.OnColor(0xFFFFFFFF));
        Assert.True(ColorMath.TryParseHex("#7C5CFF", out uint hx));
        Assert.Equal(0x7C5CFFFFu, hx);
        Assert.True(ColorMath.TryParseHex("#7C5CFF80", out uint hx2));
        Assert.Equal(0x7C5CFF80u, hx2);
        Assert.False(ColorMath.TryParseHex("#XYZ", out _));
        Assert.False(ColorMath.TryParseHex("", out _));
    }

    [Fact]
    public void Hsl_RoundTrip_AndContrastGuarantee()
    {
        var rng = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            uint c = ColorMath.Pack((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            ColorMath.ToHsl(c, out float h, out float s, out float l);
            uint back = ColorMath.FromHsl(h, s, l);
            Assert.InRange(ColorMath.R(c) - ColorMath.R(back), -1, 1);
            Assert.InRange(ColorMath.G(c) - ColorMath.G(back), -1, 1);
            Assert.InRange(ColorMath.B(c) - ColorMath.B(back), -1, 1);
        }

        foreach (uint bg in new uint[] { 0x000000FF, 0x121212FF, 0xFAFAFAFF })
        {
            for (int i = 0; i < 500; i++)
            {
                uint c = ColorMath.Pack((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
                Assert.True(ColorMath.ContrastRatio(ColorMath.EnsureContrast(c, bg), bg) >= 3.0);
            }
        }
    }

    [Theory]
    [InlineData(ThemeMode.AmoledBlack)]
    [InlineData(ThemeMode.Slate)]
    [InlineData(ThemeMode.Light)]
    public void Palettes_MeetWcag(ThemeMode mode)
    {
        ThemePalette p = ThemePalettes.Resolve(mode, true, 0xFFD400FF);
        Assert.True(ColorMath.ContrastRatio(p.OnBackground, p.Background) >= 7);
        Assert.True(ColorMath.ContrastRatio(p.OnSurfaceMuted, p.Surface) >= 4.5);
        Assert.True(ColorMath.ContrastRatio(p.Accent, p.Background) >= 3);
        Assert.True(ColorMath.ContrastRatio(p.OnAccent, p.Accent) >= 3);
    }

    [Fact]
    public void Palettes_BaseColorsAndSystemMode()
    {
        Assert.Equal(0x000000FFu, ThemePalettes.AmoledBase.Background);
        Assert.Equal(0x121212FFu, ThemePalettes.SlateBase.Background);
        Assert.Equal(ThemeMode.Light, ThemePalettes.Effective(ThemeMode.System, false));
        Assert.NotEqual(ThemeMode.Light, ThemePalettes.Effective(ThemeMode.System, true));
    }

    [Fact]
    public void DominantColor_PicksVividAndIsZeroAlloc()
    {
        var rng = new Random(7);
        byte[] img = new byte[64 * 64 * 4];
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                int o = ((y * 64) + x) * 4;
                bool red = x < 40;
                img[o] = red ? (byte)(200 + rng.Next(20)) : (byte)128;
                img[o + 1] = red ? (byte)(30 + rng.Next(10)) : (byte)128;
                img[o + 2] = red ? (byte)40 : (byte)128;
                img[o + 3] = 255;
            }
        }

        uint dom = DominantColorExtractor.Extract(img, 64, 64);
        Assert.True(ColorMath.R(dom) > 180 && ColorMath.G(dom) < 70 && ColorMath.B(dom) < 70);
        for (int i = 0; i < img.Length; i += 4)
        {
            img[i] = img[i + 1] = img[i + 2] = 20;
        }

        for (int i = 0; i < 300 * 4; i += 4)
        {
            img[i] = 30;
            img[i + 1] = 200;
            img[i + 2] = 90;
        }

        Assert.True(ColorMath.G(DominantColorExtractor.Extract(img, 64, 64)) > 150);
        Assert.Equal(0x11223344u, DominantColorExtractor.Extract(ReadOnlySpan<byte>.Empty, 0, 0, 4, 0x11223344));
        Assert.Equal(0x11223344u, DominantColorExtractor.Extract(new byte[10], 64, 64, 4, 0x11223344));
        Assert.Equal(0x11223344u, DominantColorExtractor.Extract(new byte[64], -4, int.MaxValue, 4, 0x11223344));

        byte[] big = new byte[512 * 512 * 4];
        rng.NextBytes(big);
        Assert.Equal(0, Alloc.Measure(() => DominantColorExtractor.Extract(big, 512, 512), 20, 2));
    }
}

public class LayoutAndOrientationTests
{
    private const float G = 9.80665f;

    [Theory]
    [InlineData(true, OrientationPreference.Auto, 411, 891, LayoutMode.Portrait)]
    [InlineData(true, OrientationPreference.Auto, 891, 411, LayoutMode.Landscape)]
    [InlineData(true, OrientationPreference.Auto, 1280, 800, LayoutMode.DesktopMultiPanel)]
    [InlineData(false, OrientationPreference.Auto, 1280, 720, LayoutMode.DesktopMultiPanel)]
    [InlineData(false, OrientationPreference.Auto, 700, 720, LayoutMode.Portrait)]
    [InlineData(true, OrientationPreference.CarMode, 411, 891, LayoutMode.Car)]
    public void LayoutResolver_Resolves(bool mobile, OrientationPreference pref, int w, int h, LayoutMode expected) =>
        Assert.Equal(expected, LayoutResolver.Resolve(mobile, pref, w, h));

    [Fact]
    public void OrientationDecider_ClassifiesAndVetoes()
    {
        Assert.Equal(PhysicalOrientation.Portrait, OrientationDecider.Classify(0, -G, 0, false, PhysicalOrientation.Unknown));
        Assert.Equal(PhysicalOrientation.Landscape, OrientationDecider.Classify(G, 0, 0, false, PhysicalOrientation.Unknown));
        Assert.Equal(PhysicalOrientation.Portrait, OrientationDecider.Classify(G, 0, 0, true, PhysicalOrientation.Unknown));
        Assert.Equal(PhysicalOrientation.Unknown, OrientationDecider.Classify(1, 1, -G, false, PhysicalOrientation.Landscape));
        Assert.Equal(PhysicalOrientation.Unknown, OrientationDecider.Classify(G * 0.7f, G * 0.7f, 0, false, PhysicalOrientation.Unknown));
        Assert.Equal(PhysicalOrientation.Landscape, OrientationDecider.Classify(0, 0, 0, false, PhysicalOrientation.Landscape));
        Assert.Equal(PhysicalOrientation.Unknown, OrientationDecider.Classify(3 * G, 0, 0, false, PhysicalOrientation.Unknown));
        Assert.Equal(PhysicalOrientation.Unknown, OrientationDecider.Classify(float.NaN, float.PositiveInfinity, 0, false, PhysicalOrientation.Unknown));
        // El evento del sistema refleja la pantalla (fijada por la app): no debe anular a la gravedad.
        Assert.Equal(PhysicalOrientation.Landscape, OrientationDecider.Classify(G, 0, 0, false, PhysicalOrientation.Portrait));
        Assert.Equal(PhysicalOrientation.Portrait, OrientationDecider.Classify(G, 0, 0, true, PhysicalOrientation.Landscape));
    }

    [Fact]
    public void OrientationDecider_HysteresisAndNoFlicker()
    {
        var dec = new OrientationDecider();
        PhysicalOrientation r = PhysicalOrientation.Unknown;
        int frames = 0;
        while (r == PhysicalOrientation.Unknown && frames < 200)
        {
            r = dec.Update(G, 0, 0, false, 1f / 60f);
            frames++;
        }

        Assert.Equal(PhysicalOrientation.Landscape, r);
        Assert.InRange(frames, 27, 29);

        dec = new OrientationDecider();
        for (int i = 0; i < 120; i++)
        {
            float s = (i / 10) % 2 == 0 ? G : 0;
            Assert.Equal(PhysicalOrientation.Unknown, dec.Update(s, G - s, 0, false, 1f / 60f));
        }
    }
}

public class VirtualListAndGestureTests
{
    [Fact]
    public void VisibleRange_EdgeCases()
    {
        VirtualListMath.VisibleRange(0, 800, 64, 50_000, 2, out int f0, out int l0);
        Assert.Equal((0, 15), (f0, l0));
        VirtualListMath.VisibleRange((64 * 25_000) + 10, 800, 64, 50_000, 2, out int f1, out int l1);
        Assert.Equal(24_998, f1);
        Assert.True(l1 - f1 <= VirtualListMath.PoolSize(800, 64, 2));
        VirtualListMath.VisibleRange(1e12, 800, 64, 50_000, 2, out int f2, out int l2);
        Assert.Equal(50_000, l2);
        Assert.True(f2 < l2);
        VirtualListMath.VisibleRange(double.NaN, 800, 64, 50_000, 2, out int fn, out int ln);
        Assert.Equal((0, 15), (fn, ln));
        VirtualListMath.VisibleRange(0, 800, 64, 0, 2, out int f3, out int l3);
        Assert.Equal((0, 0), (f3, l3));
        VirtualListMath.VisibleRange(0, 800, 64, 200_000_000, 2, out int f4, out int l4);
        Assert.True(f4 >= 0 && l4 > f4);
        Assert.Equal((64 * 101) - 640, VirtualListMath.ScrollToReveal(0, 100, 64, 640));
        Assert.Equal(64 * 100, VirtualListMath.ScrollToReveal(64 * 200, 100, 64, 640));
        Assert.Equal(0, VirtualListMath.MaxScroll(5, 64, 800));
    }

    [Fact]
    public void KineticScroller_StopsAndBounces()
    {
        var ks = new KineticScroller { Position = 1000 };
        ks.Fling(5000);
        int steps = 0;
        while (ks.Step(1 / 120.0, 100_000) && steps < 10_000)
        {
            steps++;
        }

        Assert.True(steps < 10_000);
        Assert.True(ks.Position > 1000);
        Assert.Equal(0, ks.Velocity);
        ks = new KineticScroller { Position = 50 };
        ks.Fling(-8000);
        steps = 0;
        while (ks.Step(1 / 120.0, 10_000) && steps < 10_000)
        {
            steps++;
        }

        Assert.Equal(0, ks.Position);
    }

    [Fact]
    public void Scrolling_IsZeroAlloc()
    {
        var ks = new KineticScroller();
        double scroll = 0;
        Assert.Equal(0, Alloc.Measure(() =>
        {
            scroll = VirtualListMath.ClampScroll(scroll + 37.5, 50_000, 64, 800);
            VirtualListMath.VisibleRange(scroll, 800, 64, 50_000, 2, out _, out _);
            ks.Step(1 / 120.0, 3_200_000);
        }, 100_000));
    }

    [Theory]
    [InlineData(3, 2, 0.1f, 0, 0, GestureKind.Tap)]
    [InlineData(3, 2, 0.6f, 0, 0, GestureKind.LongPress)]
    [InlineData(-120, 10, 0.2f, -600, 0, GestureKind.SwipeLeft)]
    [InlineData(120, 10, 0.2f, 600, 0, GestureKind.SwipeRight)]
    [InlineData(5, 140, 0.2f, 0, 900, GestureKind.SwipeDown)]
    [InlineData(-35, 2, 0.1f, -800, 0, GestureKind.SwipeLeft)]
    [InlineData(-35, 2, 0.6f, -50, 0, GestureKind.None)]
    [InlineData(80, 75, 0.2f, 500, 500, GestureKind.None)]
    public void Gestures_Classify(float dx, float dy, float t, float vx, float vy, GestureKind expected) =>
        Assert.Equal(expected, GestureMath.ClassifyRelease(dx, dy, t, vx, vy));

    [Fact]
    public void Gestures_RubberBand()
    {
        Assert.True(Math.Abs(GestureMath.Rubber(300, 100)) < 300);
        Assert.Equal(50, GestureMath.Rubber(50, 100));
    }
}

public class SessionStoreTests
{
    [Fact]
    public void RoundTrip_AndRobustParsing()
    {
        using var dir = new TempDir();
        string sp = SessionStore.PathIn(dir.Path);
        var session = new PlaybackSession(Enumerable.Range(1, 5000).Select(i => new TrackId(i)).ToArray(), 1234, 87.5, RepeatMode.All, ShuffleMode.On);
        Assert.True(SessionStore.Save(sp, session).IsSuccess);
        PlaybackSession? loaded = SessionStore.Load(sp);
        Assert.NotNull(loaded);
        Assert.Equal(5000, loaded.Queue.Length);
        Assert.Equal(5000, loaded.Queue[4999].Value);
        Assert.Equal(1234, loaded.Index);
        Assert.Equal(87.5, loaded.PositionSeconds);
        Assert.Equal(RepeatMode.All, loaded.Repeat);
        Assert.Equal(ShuffleMode.On, loaded.Shuffle);

        byte[] raw = File.ReadAllBytes(sp);
        for (int cut = 0; cut < 64; cut++)
        {
            Assert.Null(SessionStore.Parse(raw.AsSpan(0, cut)));
        }

        raw[4] = 99;
        Assert.Null(SessionStore.Parse(raw));
        Assert.Null(SessionStore.Load(dir.File("no-existe.bin")));
        Assert.Single(Directory.GetFiles(dir.Path));
    }
}

public class LibraryGroupTests
{
    [Fact]
    public async Task Groups_CaseInsensitiveGenres_HomonymAlbums_Search()
    {
        using var dir = new TempDir();
        await using var repo = new SqliteLibraryRepository(dir.File("lib.db"));
        await repo.InitializeAsync(default);
        var list = new List<Track>();
        string[] genres = ["Rock", "rock", "Jazz", "Pop"];
        for (int i = 0; i < 20_000; i++)
        {
            list.Add(TrackFactory.Make(i, $"/m/{i % 300}/t{i}.mp3") with
            {
                Metadata = TrackMetadata.Empty with { Title = "T" + i, Artist = "Artista " + (i % 400), AlbumArtist = i % 50 == 0 ? "Various" : "", Album = "Álbum " + (i % 1500), Genre = genres[i % 4], Year = 1970 + (i % 50) },
            });
        }

        list.Add(TrackFactory.Make(0, "/m/x/g1.mp3") with { Metadata = TrackMetadata.Empty with { Title = "G1", Artist = "Banda A", Album = "Greatest Hits" } });
        list.Add(TrackFactory.Make(0, "/m/x/g2.mp3") with { Metadata = TrackMetadata.Empty with { Title = "G2", Artist = "Banda B", Album = "Greatest Hits" } });
        await repo.UpsertTracksAsync(list, default);
        var albums = await repo.GetGroupsAsync(LibraryGroupKind.Album, null, default);
        var artists = await repo.GetGroupsAsync(LibraryGroupKind.Artist, null, default);
        var gens = await repo.GetGroupsAsync(LibraryGroupKind.Genre, null, default);
        Assert.Equal(3, gens.Count);
        Assert.Equal(10_000, gens.First(x => x.Name.Equals("rock", StringComparison.OrdinalIgnoreCase)).TrackCount);
        Assert.Equal(2, albums.Count(a => a.Name == "Greatest Hits"));
        Assert.Contains(artists, a => a.Name == "Banda A");
        LibraryGroup gh = albums.First(a => a.Name == "Greatest Hits" && a.Artist == "Banda A");
        Assert.Equal(1, await repo.CountTracksAsync(gh.ToQuery(), default));
        Assert.Equal(2, (await repo.GetGroupsAsync(LibraryGroupKind.Album, "greatest", default)).Count);
    }

    /// <summary>1.0.5: abrir cualquier álbum, artista o género devuelve exactamente sus pistas.</summary>
    [Fact]
    public async Task EveryGroup_OpensWithItsTracks()
    {
        using var dir = new TempDir();
        await using var repo = new SqliteLibraryRepository(dir.File("lib.db"));
        await repo.InitializeAsync(default);
        (string Album, string Artist, string AlbumArtist, string Genre)[] rows =
        [
            ("Álbum Único", "Solista", "", "Rock"),
            ("ÁLBUM ÚNICO", "Solista", "", "rock"),
            ("Recopilatorio", "Banda 1", "Varios", "Pop"),
            ("Recopilatorio", "Banda 2", "varios", "Pop"),
            ("Recopilatorio", "Banda 3 feat. X", "Varios", "Pop"),
            ("Mixto", "Dúo", "", "Jazz"),
            ("Mixto", "Dúo", "Dúo", "Jazz"),
            ("It's \"Quoted\"", "O'Brien", "", "Folk"),
            ("Sin artista", "", "", ""),
            ("Espacios ", " Espacio", "", "Ambient"),
        ];
        var list = new List<Track>();
        for (int i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            list.Add(TrackFactory.Make(0, $"/m/g/{i}.mp3") with
            {
                Metadata = TrackMetadata.Empty with { Title = "T" + i, Album = r.Album, Artist = r.Artist, AlbumArtist = r.AlbumArtist, Genre = r.Genre, TrackNumber = i + 1 },
            });
        }

        await repo.UpsertTracksAsync(list, default);
        int total = 0;
        foreach (LibraryGroupKind kind in new[] { LibraryGroupKind.Album, LibraryGroupKind.Artist, LibraryGroupKind.Genre })
        {
            foreach (LibraryGroup g in await repo.GetGroupsAsync(kind, null, default))
            {
                int count = await repo.CountTracksAsync(g.ToQuery(), default);
                Assert.True(count >= g.TrackCount, $"{kind} «{g.Name}»/«{g.Artist}»: {count} < {g.TrackCount}");
                var ids = new TrackId[count];
                Assert.Equal(count, await repo.QueryTrackIdsAsync(g.ToQuery(), 0, ids, default));
                if (kind == LibraryGroupKind.Album)
                {
                    Assert.Equal(g.TrackCount, count);
                    total += count;
                }
            }
        }

        Assert.Equal(rows.Length, total); // cada pista pertenece a exactamente un álbum
    }
}
