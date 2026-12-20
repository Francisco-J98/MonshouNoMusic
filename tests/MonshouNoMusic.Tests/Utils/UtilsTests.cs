using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Tests.Support;
using MonshouNoMusic.Utils.Hashing;
using MonshouNoMusic.Utils.IO;
using MonshouNoMusic.Utils.Numerics;
using MonshouNoMusic.Utils.Text;
using MonshouNoMusic.Utils.Time;

namespace MonshouNoMusic.Tests.Utils;

public class TextUtilsTests
{
    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(65.9, "1:05")]
    [InlineData(599, "9:59")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-3, "-0:03")]
    [InlineData(-0.4, "0:00")]
    [InlineData(double.NaN, "0:00")]
    public void TimeFormatter_Formats(double seconds, string expected)
    {
        Span<char> b = stackalloc char[16];
        Assert.True(TimeFormatter.TryFormat(seconds, b, out int w));
        Assert.Equal(expected, b[..w].ToString());
    }

    [Fact]
    public void TimeFormatter_RejectsSmallBuffer() =>
        Assert.False(TimeFormatter.TryFormat(3725, stackalloc char[3], out _));

    [Fact]
    public void DurationLabelCache_ReusesStringsWithoutAllocating()
    {
        var cache = new DurationLabelCache();
        string a = cache.Get(61.2);
        Assert.Equal("1:01", a);
        Assert.Same(a, cache.Get(61.9));
        Assert.Equal(0, Alloc.Measure(() => _ = cache.Get(61.7)));
        Assert.Equal("0:00", cache.Get(-1));
        Assert.NotNull(cache.Get(1e9));
    }

    [Theory]
    [InlineData("  AC/DC: Back in Black?. ", "AC_DC_ Back in Black_")]
    [InlineData("con", "con_")]
    [InlineData("normal name", "normal name")]
    public void PathSanitizer_SanitizesFileNames(string input, string expected) =>
        Assert.Equal(expected, PathSanitizer.SanitizeFileName(input));

    [Theory]
    [InlineData(" ... ")]
    [InlineData("")]
    [InlineData("   ")]
    public void PathSanitizer_EmptyAfterCleanupIsNull(string input) =>
        Assert.Null(PathSanitizer.SanitizeFileName(input));

    [Theory]
    [InlineData("COM1.mp3", true)]
    [InlineData("lpt9", true)]
    [InlineData("nul.txt", true)]
    [InlineData("console", false)]
    public void PathSanitizer_ReservedWindowsNames(string name, bool reserved) =>
        Assert.Equal(reserved, PathSanitizer.IsReservedWindowsName(name));

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("x\0y")]
    [InlineData("..")]
    public void PathSanitizer_RejectsTraversalAndSeparators(string name)
    {
        Assert.False(PathSanitizer.IsValidFileName(name));
        string? s = PathSanitizer.SanitizeFileName(name);
        Assert.True(s is null || (s.IndexOfAny(['/', '\\', '\0']) < 0 && s != ".." && s != "."));
    }

    [Fact]
    public void PathSanitizer_LimitsLength()
    {
        string? s = PathSanitizer.SanitizeFileName(new string('a', 1000));
        Assert.NotNull(s);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(s), 1, 255);
    }

    [Theory]
    [InlineData("Beyoncé — Café  Straße!", "beyonce cafe strasse")]
    [InlineData("  ÁRBOL  ", "arbol")]
    [InlineData("", "")]
    public void SearchNormalizer_FoldsCaseAndDiacritics(string input, string expected) =>
        Assert.Equal(expected, SearchNormalizer.Normalize(input));

    [Fact]
    public void TextSanitizer_RemovesControlCharsAndTruncates()
    {
        Assert.Equal("ab", TextSanitizer.Clean("a\u0001b", 10, multiline: false));
        Assert.Equal("a b", TextSanitizer.Clean("a\nb", 10, multiline: false));
        Assert.Equal("a\nb", TextSanitizer.Clean("a\r\nb", 10, multiline: true));
        Assert.Equal(5, TextSanitizer.Clean(new string('x', 50), 5, multiline: false).Length);
        Assert.Equal(string.Empty, TextSanitizer.Clean(null, 5, multiline: false));
        // No parte pares sustitutos (emoji) al truncar.
        string emoji = TextSanitizer.Clean("ab🎵🎵", 3, multiline: false);
        Assert.False(char.IsHighSurrogate(emoji[^1]));
    }
}

public class HashingAndSnifferTests
{
    [Fact]
    public void Fnv_IsStableAndPathInsensitive()
    {
        Assert.Equal(Fnv1a64.Hash("abc".AsSpan()), Fnv1a64.Hash("abc".AsSpan()));
        Assert.NotEqual(Fnv1a64.Hash("abc".AsSpan()), Fnv1a64.Hash("abd".AsSpan()));
        Assert.Equal(Fnv1a64.HashPathIgnoreCase("C:\\Music\\A.mp3"), Fnv1a64.HashPathIgnoreCase("c:/music/a.mp3"));
        Assert.NotEqual(Fnv1a64.ArtworkKeyForFile("/a.mp3", 1), Fnv1a64.ArtworkKeyForFile("/a.mp3", 2));
        // Vector conocido de FNV-1a 64 bits.
        Assert.Equal(0xcbf29ce484222325UL, Fnv1a64.Hash(ReadOnlySpan<byte>.Empty));
        Assert.Equal(0xaf63dc4c8601ec8cUL, Fnv1a64.Hash("a"u8));
    }

    [Fact]
    public void Sniffer_DetectsFormatsByContent()
    {
        Assert.Equal(AudioFormat.Flac, AudioFormatSniffer.Detect("fLaC\0\0\0\x22"u8, out _));
        byte[] id3 = new byte[64];
        "ID3"u8.CopyTo(id3);
        id3[3] = 4;
        id3[9] = 10;
        id3[20] = 0xFF;
        id3[21] = 0xFB;
        id3[22] = 0x90;
        Assert.Equal(AudioFormat.Mp3, AudioFormatSniffer.Detect(id3, out int len));
        Assert.Equal(20, len);
        Assert.Equal(AudioFormat.Wav, AudioFormatSniffer.Detect("RIFF\0\0\0\0WAVEfmt "u8, out _));
        Assert.Equal(AudioFormat.OggVorbis, AudioFormatSniffer.Detect(OggVorbisHeader(), out _));
        Assert.Equal(AudioFormat.Unknown, AudioFormatSniffer.Detect([1, 2, 3, 4, 5], out _));
        Assert.Equal(AudioFormat.Unknown, AudioFormatSniffer.Detect(ReadOnlySpan<byte>.Empty, out _));
    }

    private static byte[] OggVorbisHeader()
    {
        byte[] b = new byte[64];
        "OggS"u8.CopyTo(b);
        b[26] = 1;
        b[27] = 30;
        b[28] = 1;
        "vorbis"u8.CopyTo(b.AsSpan(29));
        return b;
    }

    [Theory]
    [InlineData(".mp3", AudioFormat.Mp3)]
    [InlineData(".FLAC", AudioFormat.Flac)]
    [InlineData(".ogg", AudioFormat.OggVorbis)]
    [InlineData(".wav", AudioFormat.Wav)]
    [InlineData(".txt", AudioFormat.Unknown)]
    [InlineData("", AudioFormat.Unknown)]
    public void Sniffer_FromExtension(string ext, AudioFormat expected) =>
        Assert.Equal(expected, AudioFormatSniffer.FromExtension(ext));

    [Fact]
    public void Sniffer_DetectFileOnFixtures()
    {
        Assert.Equal(AudioFormat.Mp3, AudioFormatSniffer.DetectFile(Fixtures.Get("Library", "Album", "01.mp3")));
        Assert.Equal(AudioFormat.OggVorbis, AudioFormatSniffer.DetectFile(Fixtures.Get("Library", "Album", "02.ogg")));
        Assert.Equal(AudioFormat.Flac, AudioFormatSniffer.DetectFile(Fixtures.Get("Library", "Album", "03.flac")));
        Assert.Equal(AudioFormat.Wav, AudioFormatSniffer.DetectFile(Fixtures.Get("Library", "Album", "04.wav")));
        Assert.Equal(AudioFormat.Unknown, AudioFormatSniffer.DetectFile("/no/existe.mp3"));
    }

    [Fact]
    public void Sniffer_Id3LengthIsSynchsafeAndBounded()
    {
        byte[] h = new byte[10];
        "ID3"u8.CopyTo(h);
        h[3] = 4;
        h[6] = 0x7F;
        h[7] = 0x7F;
        h[8] = 0x7F;
        h[9] = 0x7F;
        Assert.True(AudioFormatSniffer.TryGetId3v2Length(h, out int len));
        Assert.Equal((1 << 28) - 1 + 10, len);
        h[6] = 0x80; // no synchsafe → inválido
        Assert.False(AudioFormatSniffer.TryGetId3v2Length(h, out _));
    }
}

public class FileUtilsTests
{
    [Fact]
    public void AtomicFile_CreatesAndReplacesWithoutLeftovers()
    {
        using var dir = new TempDir();
        string f = dir.File("a.bin");
        Assert.True(AtomicFile.WriteAllBytes(f, "uno"u8).IsSuccess);
        Assert.True(AtomicFile.WriteAllBytes(f, "dos"u8).IsSuccess);
        Assert.Equal("dos", File.ReadAllText(f));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task AtomicFile_CancelledOrFailingWriterKeepsOriginal()
    {
        using var dir = new TempDir();
        string f = dir.File("a.bin");
        AtomicFile.WriteAllBytes(f, "original"u8);
        Result cancelled = await AtomicFile.WriteAsync(f, 0, static async (s, _, ct) =>
        {
            await s.WriteAsync("xx"u8.ToArray(), ct);
            throw new OperationCanceledException();
        }, default);
        Assert.Equal(ErrorCode.Cancelled, cancelled.Error);
        Result failed = await AtomicFile.WriteAsync(f, 0, static (_, _, _) => throw new IOException("disco lleno"), default);
        Assert.True(failed.IsFailure);
        Assert.Equal("original", File.ReadAllText(f));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void AtomicFile_CleanupOrphansRemovesOnlyTemps()
    {
        using var dir = new TempDir();
        string keep = dir.File("keep.mp3");
        File.WriteAllText(keep, "x");
        File.WriteAllText(AtomicFile.CreateTempPath(dir.File("a.bin")), "tmp");
        Assert.Equal(1, AtomicFile.CleanupOrphans(dir.Path));
        Assert.True(File.Exists(keep));
        Assert.Equal(0, AtomicFile.CleanupOrphans(dir.File("no-existe")));
    }

    [Fact]
    public void AtomicFile_MapsExceptions()
    {
        Assert.Equal(ErrorCode.FileNotFound, AtomicFile.MapException(new FileNotFoundException()));
        Assert.Equal(ErrorCode.AccessDenied, AtomicFile.MapException(new UnauthorizedAccessException()));
        Assert.Equal(ErrorCode.Cancelled, AtomicFile.MapException(new OperationCanceledException()));
    }

    [Theory]
    [InlineData("/music", "/music/a/b.mp3", true)]
    [InlineData("/music", "/music", true)]
    [InlineData("/music", "/musicX/a.mp3", false)]
    [InlineData("/music", "/music/../etc/passwd", false)]
    [InlineData("/music/", "/music/a.mp3", true)]
    [InlineData("/music", "/music/./a/../b.mp3", true)]
    [InlineData("/music/sub/..", "/music/a.mp3", true)]
    public void PathUtils_IsUnderRoot(string root, string path, bool expected) =>
        Assert.Equal(expected, PathUtils.IsUnderRoot(root, path));

    [Fact]
    public void PathUtils_AvailablePathAddsSuffix()
    {
        using var dir = new TempDir();
        string desired = dir.File("a.mp3");
        Assert.Equal(desired, PathUtils.GetAvailablePath(desired));
        File.WriteAllText(desired, "x");
        string next = PathUtils.GetAvailablePath(desired);
        Assert.NotEqual(desired, next);
        Assert.False(File.Exists(next));
        Assert.EndsWith(".mp3", next);
    }

    [Fact]
    public void SafeFileProbe_HandlesMissingAndShortFiles()
    {
        using var dir = new TempDir();
        Assert.Equal(ErrorCode.FileNotFound, SafeFileProbe.Probe(dir.File("x")).Error);
        string f = dir.File("short.bin");
        File.WriteAllBytes(f, [1, 2, 3]);
        Assert.Equal(ErrorCode.TruncatedFile, SafeFileProbe.Probe(f).Error); // < 128 B no es audio plausible
        File.WriteAllBytes(f, new byte[200]);
        Assert.Equal(200, SafeFileProbe.Probe(f).Value.Length);
        Span<byte> buf = stackalloc byte[10];
        Result<int> r = SafeFileProbe.TryReadBytes(f, 195, buf);
        Assert.True(r.IsSuccess);
        Assert.Equal(5, r.Value);
        Assert.True(SafeFileProbe.IsDirectoryWritable(dir.Path));
        Assert.False(SafeFileProbe.IsDirectoryWritable(dir.File("no-existe")));
    }
}

public class AudioMathTests
{
    [Fact]
    public void GainAndPeak_SimdMatchesScalar()
    {
        float[] buf = new float[1001];
        Array.Fill(buf, 0.5f);
        buf[1000] = -0.75f;
        AudioMath.ApplyGain(buf, 2f);
        Assert.Equal(1f, buf[0]);
        Assert.Equal(-1.5f, buf[1000]);
        Assert.Equal(1.5f, AudioMath.Peak(buf));
        float[] dst = new float[1001];
        AudioMath.MixInto(dst, buf, 0.5f);
        Assert.Equal(0.5f, dst[3]);
        Assert.Equal(0, Alloc.Measure(() =>
        {
            AudioMath.ApplyGain(buf, 1.0001f);
            _ = AudioMath.Peak(buf);
        }));
    }

    [Fact]
    public void Crossfade_IsEqualPower()
    {
        for (float t = 0; t <= 1; t += 0.05f)
        {
            AudioMath.EqualPowerCrossfade(t, out float o, out float i);
            Assert.InRange((o * o) + (i * i), 0.9999f, 1.0001f);
        }

        AudioMath.EqualPowerCrossfade(-5, out float o0, out float i0);
        Assert.Equal(1f, o0, 4);
        Assert.Equal(0f, i0, 4);
    }

    [Fact]
    public void Decibels_RoundTrip()
    {
        Assert.Equal(1f, AudioMath.DbToLinear(0), 5);
        Assert.Equal(0.5f, AudioMath.DbToLinear(-6.0206f), 3);
        Assert.Equal(-6.02f, AudioMath.LinearToDb(0.5f), 2);
        Assert.Equal(0f, AudioMath.DbToLinear(-200));
    }

    [Fact]
    public void ReplayGain_PreventsClipping()
    {
        Assert.Equal(AudioMath.DbToLinear(-3), AudioMath.ReplayGainLinear(-3, 0.5f, 0, preventClipping: true), 4);
        // +12 dB con pico 0,9 → limitado a 1/0,9.
        Assert.Equal(1f / 0.9f, AudioMath.ReplayGainLinear(12, 0.9f, 0, preventClipping: true), 3);
        Assert.Equal(AudioMath.DbToLinear(12), AudioMath.ReplayGainLinear(12, 0.9f, 0, preventClipping: false), 3);
        Assert.False(float.IsNaN(AudioMath.ReplayGainLinear(float.NaN, float.NaN, 0, true)));
    }

    [Fact]
    public void FramesAndBands()
    {
        Assert.Equal(44100, AudioMath.SecondsToFrames(1, 44100));
        Assert.Equal(0.5, AudioMath.FramesToSeconds(22050, 44100));
        Assert.Equal(0, AudioMath.FramesToSeconds(10, 0));
        Assert.Equal(20f, AudioMath.LogBandFrequency(0, 10, 20, 20000), 1);
        Assert.Equal(20000f, AudioMath.LogBandFrequency(9, 10, 20, 20000), 0);
        Assert.InRange(AudioMath.SmoothingFactor(1f / 60f, 0.1f), 0f, 1f);
    }
}

public class ClockTests
{
    [Fact]
    public void RateLimiter_TicksAtConfiguredRate()
    {
        var limiter = new RateLimiter(10);
        int ticks = 0;
        for (int i = 0; i < 600; i++)
        {
            if (limiter.Tick(1.0 / 60.0))
            {
                ticks++;
            }
        }

        Assert.InRange(ticks, 99, 101);
        limiter.SetRate(0);
        Assert.True(limiter.Tick(0.001));
    }

    [Fact]
    public void Monotonic_Advances()
    {
        long t = MonotonicClock.Now();
        Thread.Sleep(5);
        Assert.True(MonotonicClock.SecondsSince(t) > 0.003);
        Assert.True(MonotonicClock.ElapsedSince(t) > TimeSpan.Zero);
    }
}

public class MusicDirectoryDiscoveryTests
{
    private static readonly string[] Roots = ["/storage/emulated/0", "/storage/1A2B-3C4D"];

    [Fact]
    public void TopLevelFoldersPerVolume_IncludingSdCard()
    {
        string[] paths =
        [
            "/storage/emulated/0/Music/Rock/a.mp3",
            "/storage/emulated/0/Music/b.flac",
            "/storage/emulated/0/Download/c.mp3",
            "/storage/emulated/0/Android/media/com.app/d.ogg",
            "/storage/emulated/0/.hidden/e.mp3",
            "/storage/1A2B-3C4D/Musica/Pop/f.mp3",
            "/data/user/0/app/g.mp3",
            "",
        ];
        IReadOnlyList<string> dirs = MusicDirectoryDiscovery.TopLevelDirectories(Roots, paths);
        Assert.Equal(
            ["/storage/emulated/0/Download", "/storage/emulated/0/Music", "/storage/1A2B-3C4D/Musica"],
            dirs.OrderBy(d => d.Contains("1A2B", StringComparison.Ordinal)).ThenBy(d => d, StringComparer.Ordinal));
    }

    [Fact]
    public void LooseFileInVolumeRoot_WatchesWholeVolume()
    {
        IReadOnlyList<string> dirs = MusicDirectoryDiscovery.TopLevelDirectories(
            Roots, ["/storage/1A2B-3C4D/suelta.mp3", "/storage/1A2B-3C4D/Musica/x.mp3"]);
        Assert.Equal(["/storage/1A2B-3C4D"], dirs);
    }

    [Fact]
    public void NoAudio_NoFolders() =>
        Assert.Empty(MusicDirectoryDiscovery.TopLevelDirectories(Roots, []));
}
