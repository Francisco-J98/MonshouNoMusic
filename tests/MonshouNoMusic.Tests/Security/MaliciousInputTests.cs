using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.Storage.Scanning;
using MonshouNoMusic.Tests.Support;
using MonshouNoMusic.Utils.Numerics;
using Xunit;

namespace MonshouNoMusic.Tests.Security;

/// <summary>Regresiones de la auditoría de seguridad de la 1.1.1: ficheros hostiles y pérdida de datos.</summary>
public class MaliciousInputTests
{
    private static readonly BasicMetadataReader s_reader = new();

    [Fact]
    public void Ogg_ThousandsOfArtists_StaysBoundedAndFast()
    {
        using var dir = new TempDir();
        string file = dir.File("a.ogg");
        File.WriteAllBytes(file, Ogg(Comments(Enumerable.Range(0, 4000).Select(i => "ARTIST=" + i.ToString("x8") + new string('e', 4000))), 44100, 441000));
        var sw = Stopwatch.StartNew();
        var read = s_reader.Read(file, default);
        Assert.True(read.IsSuccess);
        Assert.InRange(read.Value!.Metadata.Artist.Length, 1, MetadataSanitizer.MaxFieldLength);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"{sw.ElapsedMilliseconds} ms"); // antes, 20 s
    }

    [Fact]
    public void Tags_AreTruncatedAndStrippedOfControls()
    {
        using var dir = new TempDir();
        string file = dir.File("a.ogg");
        File.WriteAllBytes(file, Ogg(Comments(["TITLE=a\0b\u0007c", "ALBUM=" + new string('A', 900_000)]), 44100, 441000));
        var meta = s_reader.Read(file, default).Value!.Metadata;
        Assert.Equal("abc", meta.Title);
        Assert.Equal(MetadataSanitizer.MaxFieldLength, meta.Album.Length);
    }

    [Fact]
    public void Ogg_ImpossibleDuration_DoesNotThrow()
    {
        using var dir = new TempDir();
        string file = dir.File("a.ogg");
        File.WriteAllBytes(file, Ogg(Comments(["TITLE=x"]), 1, long.MaxValue / 2));
        var read = s_reader.Read(file, default);
        Assert.True(read.IsSuccess);
        Assert.Equal(TimeSpan.Zero, read.Value!.Audio.Duration);
    }

    [Theory]
    [InlineData(1000, 1000, true)]
    [InlineData(6000, 6000, true)]
    [InlineData(8000, 8000, false)]
    [InlineData(16384, 16384, false)]
    [InlineData(0, 10, false)]
    public void Artwork_IsRejectedByDeclaredSizeBeforeDecoding(int width, int height, bool accepted)
    {
        using var dir = new TempDir();
        string song = dir.File("a.flac");
        File.Copy(Fixtures.Flac("s16.flac"), song);
        byte[] png = new byte[64];
        ((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]).CopyTo(png);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        File.WriteAllBytes(dir.File("cover.png"), png);
        Assert.Equal(accepted, s_reader.ReadArtwork(song, default).IsSuccess);
    }

    [Fact]
    public void Bmp_MinValueDimensions_DoNotOverflow()
    {
        byte[] bmp = new byte[64];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), int.MinValue);
        ImageProbe.Detect(bmp, out int width, out int height);
        Assert.False(ImageProbe.IsSafeToDecode(width, height));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Overwrite_FailedRestore_KeepsBackupAndRecoversLater(bool cancelled)
    {
        using var dir = new TempDir();
        string song = dir.File("s.flac"), prepared = dir.File("p.flac"), scratch = dir.Sub("scratch");
        File.Copy(Fixtures.Flac("s16.flac"), song);
        File.Copy(song, prepared);
        byte[] original = File.ReadAllBytes(song);
        StorageLocation target = StorageLocation.FromPath(song, StorageVolumeKind.Internal);
        var broken = new BrokenGateway(cancelled);
        if (cancelled)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => OverwriteJournal.OverwriteWithBackupAsync(scratch, broken, s_reader, target, prepared, default));
        }
        else
        {
            Assert.True((await OverwriteJournal.OverwriteWithBackupAsync(scratch, broken, s_reader, target, prepared, default)).IsFailure);
        }

        Assert.False(s_reader.Read(song, default).IsSuccess);
        Assert.Single(Directory.GetFiles(scratch, "*.bak"));

        // Arranque con el permiso rechazado: la copia sigue ahí.
        Assert.Equal(0, await OverwriteJournal.RecoverAsync(scratch, broken, s_reader, default));
        Assert.Single(Directory.GetFiles(scratch, "*.bak"));

        // Siguiente arranque, con permiso: la canción vuelve y se limpia.
        Assert.Equal(1, await OverwriteJournal.RecoverAsync(scratch, new DirectGateway(false), s_reader, default));
        Assert.Equal(original, File.ReadAllBytes(song));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public async Task Overwrite_DeniedConsent_LeavesNoFilesBehind()
    {
        using var dir = new TempDir();
        string song = dir.File("s.flac"), prepared = dir.File("p.flac"), scratch = dir.Sub("scratch");
        File.Copy(Fixtures.Flac("s16.flac"), song);
        File.Copy(song, prepared);
        var denied = new BrokenGateway(false, touchFile: false);
        Assert.True((await OverwriteJournal.OverwriteWithBackupAsync(scratch, denied, s_reader, StorageLocation.FromPath(song, StorageVolumeKind.Internal), prepared, default)).IsFailure);
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public void Lrc_ManyOpenBrackets_IsLinear()
    {
        var sw = Stopwatch.StartNew();
        LrcFormat.Parse(new string('<', LrcFormat.MaxFileBytes - 1));
        LrcFormat.Parse(new string('<', LrcFormat.MaxFileBytes - 2) + ">");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.ElapsedMilliseconds} ms"); // antes, 15 s
        Assert.Equal("Hola mundo", LrcFormat.Parse("[00:01.00]<00:01.00>Hola <1000:02.500>mundo").Lines[0].Text);
    }

    [Fact]
    public void Flac_ThousandsOfFakeFrames_GivesUpQuickly()
    {
        var decoder = new FlacDecoder();
        Assert.True(decoder.Open(new MemoryStream(FlacWithBadFrames(5000)), leaveOpen: true).IsSuccess);
        var sw = Stopwatch.StartNew();
        Assert.Equal(-1, decoder.Read(new float[8192]));
        Assert.True(decoder.CorruptFrameCount < 300);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.ElapsedMilliseconds} ms"); // antes, 7 s
        decoder.Dispose();
    }

    [Theory]
    [InlineData(2000f)]
    [InlineData(float.MaxValue)]
    [InlineData(60f)]
    public void ReplayGain_IsClamped(float gainDb) =>
        Assert.InRange(AudioMath.ReplayGainLinear(gainDb, float.NaN, 0f, true), 1f, 16f);

    [Fact]
    public async Task M3u_TooManyEntries_IsRejected()
    {
        using var dir = new TempDir();
        var repo = new SqliteLibraryRepository(dir.File("l.db"));
        Assert.True((await repo.InitializeAsync(default)).IsSuccess);
        string list = dir.File("x.m3u8");
        File.WriteAllText(list, string.Concat(Enumerable.Repeat("z\n", M3u8PlaylistInterop.MaxEntries + 1)));
        var interop = new M3u8PlaylistInterop(repo, new SqlitePlaylistRepository(repo, new AppEventHub()));
        Assert.Equal(ErrorCode.InvalidArgument, (await interop.ImportM3u8Async(list, "n", default)).Error);
    }

    [Fact]
    public async Task Scanner_SkipsNamedPipes()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var dir = new TempDir();
        string music = dir.Sub("music");
        using (Process mkfifo = Process.Start("mkfifo", Path.Join(music, "a.mp3")))
        {
            await mkfifo.WaitForExitAsync();
        }

        var repo = new SqliteLibraryRepository(dir.File("l.db"));
        Assert.True((await repo.InitializeAsync(default)).IsSuccess);
        var folder = new LibraryFolder(new LibraryFolderId(1), music, StorageVolumeKind.Internal, true, true, DateTime.UtcNow, null);
        var scan = await new LibraryScanner(repo, s_reader, new AppEventHub()).ScanFolderAsync(folder, default).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(scan.IsSuccess);
        Assert.Equal(1, scan.Value.Errors);
    }

    // ------------------------------------------------------------------ Ayudas

    /// <summary>La primera escritura trunca el fichero y falla; las siguientes se deniegan.</summary>
    private sealed class BrokenGateway(bool cancel, bool touchFile = true) : IPlatformFileGateway
    {
        private bool _written;

        public bool CanReplaceInPlace(in StorageLocation location) => false;

        public Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken)
        {
            if (_written || !touchFile)
            {
                return Task.FromResult(Result.Fail(ErrorCode.UserConsentDenied));
            }

            _written = true;
            File.WriteAllBytes(location.FilePath, new byte[1000]);
            return cancel ? throw new OperationCanceledException() : Task.FromResult(Result.Fail(ErrorCode.IoError));
        }

        public Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void NotifyMediaChanged(string oldPath, string? newPath)
        {
        }
    }

    private static byte[] Comments(IEnumerable<string> entries)
    {
        List<byte[]> list = [.. entries.Select(Encoding.UTF8.GetBytes)];
        var ms = new MemoryStream();
        ms.WriteByte(3);
        ms.Write("vorbis"u8);
        ms.Write(new byte[4]);
        ms.Write(BitConverter.GetBytes(list.Count));
        foreach (byte[] entry in list)
        {
            ms.Write(BitConverter.GetBytes(entry.Length));
            ms.Write(entry);
        }

        return ms.ToArray();
    }

    private static byte[] Ogg(byte[] comment, int sampleRate, long granule)
    {
        var ms = new MemoryStream();
        byte[] ident = new byte[30];
        ident[0] = 1;
        "vorbis"u8.CopyTo(ident.AsSpan(1));
        ident[11] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(ident.AsSpan(12), sampleRate);
        WritePacket(ms, ident, 0);
        WritePacket(ms, comment, 0);
        WritePacket(ms, new byte[2000], granule);
        return ms.ToArray();
    }

    private static void WritePacket(MemoryStream ms, byte[] packet, long granule)
    {
        int pos = 0;
        bool done = false;
        while (!done)
        {
            var segments = new List<byte>(255);
            int start = pos;
            while (segments.Count < 255 && !done)
            {
                int length = Math.Min(255, packet.Length - pos);
                segments.Add((byte)length);
                pos += length;
                done = length < 255;
            }

            byte[] header = new byte[27];
            "OggS"u8.CopyTo(header);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(6), granule);
            header[14] = 1;
            header[26] = (byte)segments.Count;
            ms.Write(header);
            ms.Write(segments.ToArray());
            ms.Write(packet, start, pos - start);
        }
    }

    /// <summary>FLAC cuyas tramas tienen cabecera válida (CRC-8), LPC de orden 32 y residuo de 0 bits, con CRC-16 falso.</summary>
    private static byte[] FlacWithBadFrames(int count)
    {
        byte[] info = File.ReadAllBytes(Fixtures.Flac("s16.flac")).AsSpan(8, 34).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(info, 32768);
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(2), 32768);
        info.AsSpan(4, 6).Clear();
        int channels = ((info[12] >> 1) & 7) + 1;
        var bits = new List<bool>();
        Put(bits, 0x7FFC, 15);
        Put(bits, 0, 1);
        Put(bits, 15, 4);
        Put(bits, 0, 4);
        Put(bits, channels - 1, 4);
        Put(bits, 0, 12);
        Put(bits, FlacCrc.Crc8(Pack(bits)), 8);
        for (int c = 0; c < channels; c++)
        {
            Put(bits, 63 << 1, 8);
            for (int i = 0; i < 32; i++)
            {
                Put(bits, 1, 16);
            }

            Put(bits, 11, 4);
            Put(bits, 0, 5);
            for (int i = 0; i < 32; i++)
            {
                Put(bits, 1, 12);
            }

            Put(bits, 0, 6);
            Put(bits, 15, 4);
            Put(bits, 0, 5);
        }

        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        Put(bits, 0xBEEF, 16);
        byte[] frame = Pack(bits);
        var ms = new MemoryStream();
        ms.Write("fLaC"u8);
        ms.Write([0x80, 0, 0, 34]);
        ms.Write(info);
        for (int i = 0; i < count; i++)
        {
            ms.Write(frame);
        }

        return ms.ToArray();
    }

    private static void Put(List<bool> bits, int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }

    private static byte[] Pack(List<bool> bits)
    {
        byte[] result = new byte[(bits.Count + 7) / 8];
        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                result[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return result;
    }
}
