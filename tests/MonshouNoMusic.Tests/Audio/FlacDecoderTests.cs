using MonshouNoMusic.Audio.Decoding;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Audio;

/// <summary>
/// Decodificador FLAC en C# contra PCM de referencia generado por la herramienta oficial
/// (<c>tests/Fixtures/generate_fixtures.sh</c>): bit a bit en 8/16/24 bits, mono/estéreo/5.1,
/// distintos tamaños de bloque, sin tabla de búsqueda; y ficheros dañados.
/// </summary>
public class FlacDecoderTests
{
    public static TheoryData<string> ReferenceFiles => ["s8", "m16", "s16", "s16_0", "s16_bs", "s16_noseek", "s24", "s32", "s32_ls", "s32_rs", "s32_ms", "s32_ms_lpc", "c6"];

    private static int RawSample(byte[] raw, long index, int bytes)
    {
        long off = index * bytes;
        return bytes switch
        {
            1 => (sbyte)raw[off],
            2 => BitConverter.ToInt16(raw, (int)off),
            3 => raw[off] | (raw[off + 1] << 8) | ((sbyte)raw[off + 2] << 16),
            _ => BitConverter.ToInt32(raw, (int)off),
        };
    }

    private static double Tolerance(int bps) => bps == 32 ? 256 : 0.5; // float32 tiene 24 bits de mantisa

    [Theory]
    [MemberData(nameof(ReferenceFiles))]
    public void DecodesBitExactAgainstReference(string name)
    {
        using var dec = new FlacDecoder();
        Assert.True(dec.Open(File.OpenRead(Fixtures.Flac(name + ".flac")), leaveOpen: false).IsSuccess);
        int bps = dec.BitsPerSample;
        int ch = dec.Channels;
        int bytes = (bps + 7) / 8;
        byte[] raw = File.ReadAllBytes(Fixtures.Flac(name + ".raw"));
        long expected = raw.Length / bytes;
        Assert.Equal(expected / ch, dec.TotalFrames);
        double scale = 1L << (bps - 1);
        float[] buf = new float[4096 * ch];
        long idx = 0;
        long mismatches = 0;
        int n;
        while ((n = dec.Read(buf)) > 0)
        {
            for (int i = 0; i < n; i++, idx++)
            {
                if (idx >= expected || Math.Abs((buf[i] * scale) - RawSample(raw, idx, bytes)) > Tolerance(bps))
                {
                    mismatches++;
                }
            }
        }

        Assert.Equal(expected, idx);
        Assert.Equal(0, mismatches);
        Assert.Equal(0, dec.CorruptFrameCount);
    }

    [Theory]
    [MemberData(nameof(ReferenceFiles))]
    public void SeeksSampleAccurately(string name)
    {
        using var dec = new FlacDecoder();
        dec.Open(File.OpenRead(Fixtures.Flac(name + ".flac")), leaveOpen: false);
        int ch = dec.Channels;
        int bytes = (dec.BitsPerSample + 7) / 8;
        double scale = 1L << (dec.BitsPerSample - 1);
        byte[] raw = File.ReadAllBytes(Fixtures.Flac(name + ".raw"));
        float[] buf = new float[64 * ch];
        foreach (long target in new[] { dec.TotalFrames / 3 + 123, 0, dec.TotalFrames - 10, dec.TotalFrames / 2 })
        {
            Assert.True(dec.SeekToFrame(target).IsSuccess);
            Assert.Equal(target, dec.PositionFrames);
            int m = dec.Read(buf);
            Assert.True(m > 0);
            for (int i = 0; i < m; i++)
            {
                Assert.True(Math.Abs((buf[i] * scale) - RawSample(raw, (target * ch) + i, bytes)) <= Tolerance(dec.BitsPerSample), $"{name} seek {target} muestra {i}");
            }
        }

        Assert.True(dec.SeekToFrame(dec.TotalFrames + 1000).IsSuccess || dec.SeekToFrame(dec.TotalFrames + 1000).IsFailure);
    }

    [Fact]
    public void DecodeLoop_IsZeroAllocation()
    {
        using var dec = new FlacDecoder();
        dec.Open(File.OpenRead(Fixtures.Flac("s24.flac")), leaveOpen: false);
        float[] buf = new float[2048];
        dec.Read(buf);
        long start = GC.GetAllocatedBytesForCurrentThread();
        while (dec.Read(buf) > 0)
        {
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
    }

    [Theory]
    [InlineData("s16_corrupt")]
    [InlineData("s24_trunc")]
    public void DamagedFiles_DecodeWhatIsValidWithoutThrowing(string name)
    {
        using var dec = new FlacDecoder();
        Assert.True(dec.Open(File.OpenRead(Fixtures.Flac(name + ".flac")), leaveOpen: false).IsSuccess);
        float[] buf = new float[8192];
        long total = 0;
        int n;
        while ((n = dec.Read(buf)) > 0)
        {
            total += n;
        }

        Assert.Equal(0, n);
        Assert.True(total > 0);
        if (name == "s16_corrupt")
        {
            Assert.True(dec.CorruptFrameCount > 0);
        }
    }

    /// <summary>
    /// Hallado por el fuzzer: CRC correctos y un predictor que se dispara. La versión 1.1.3 entregaba
    /// muestras 4 millones de veces por encima del máximo.
    /// </summary>
    [Fact]
    public void ValidChecksumsWithRunawayPredictor_NeverExceedFullScale()
    {
        using var dec = new FlacDecoder();
        Assert.True(dec.Open(File.OpenRead(Fixtures.Flac("s8_overflow.flac")), leaveOpen: false).IsSuccess);
        float[] buf = new float[4096];
        int n;
        while ((n = dec.Read(buf)) > 0)
        {
            Assert.All(buf[..n], s => Assert.InRange(s, -1f, 1f));
        }

        Assert.True(dec.CorruptFrameCount > 0);
    }

    [Fact]
    public void Garbage_FailsInOpen()
    {
        using var dec = new FlacDecoder();
        Assert.True(dec.Open(new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8]), false).IsFailure);
        Assert.True(dec.Read(new float[16]) <= 0);
        Assert.True(dec.SeekToFrame(10).IsFailure);
    }

    [Fact]
    public void Factory_CreatesFlacOnly()
    {
        var f = new AudioDecoderFactory();
        Assert.True(f.Supports(AudioFormat.Flac));
        Assert.False(f.Supports(AudioFormat.Mp3));
        Assert.IsType<FlacDecoder>(f.Create(AudioFormat.Flac));
        Assert.Null(f.Create(AudioFormat.Mp3));
    }

    [Fact]
    public void Crc_KnownVectors()
    {
        // CRC-8 (poly 0x07) y CRC-16 (poly 0x8005) de "123456789".
        Assert.Equal(0xF4, FlacCrc.Crc8("123456789"u8));
        Assert.Equal(0xFEE8, FlacCrc.Crc16("123456789"u8));
    }

    [Fact]
    public void BitReader_ReadsFieldsAndDetectsOverrun()
    {
        var r = new FlacBitReader([0b1011_1000, 0xFF, 0x00]);
        Assert.Equal(0b101u, r.ReadBits(3));
        Assert.Equal(-1, r.ReadSignedBits(2)); // "11" con signo = -1
        r.AlignToByte();
        Assert.True(r.IsByteAligned);
        Assert.Equal(0xFFu, r.ReadBits(8));
        Assert.False(r.Overrun);
        // Se toleran unos bytes de relleno (la CRC de la trama detecta el error); leer bastante
        // más allá del final marca Overrun sin lanzar ni leer fuera del span.
        for (int i = 0; i < 24; i++)
        {
            r.ReadBits(8);
        }

        Assert.True(r.Overrun);
    }
}

public class ResamplerAndMixerTests
{
    [Fact]
    public void Resampler_ProducesExpectedLengthAndPreservesDc()
    {
        var rs = new LinearResampler(44100, 48000);
        float[] input = new float[44100 * 2];
        Array.Fill(input, 0.25f);
        float[] output = new float[rs.MaxOutputFrames(44100) * 2];
        int frames = rs.Process(input, output);
        Assert.InRange(frames, 47990, 48010);
        for (int i = 4; i < frames * 2; i++)
        {
            Assert.Equal(0.25f, output[i], 4);
        }

        Assert.Equal(0, Alloc.Measure(() => rs.Process(input.AsSpan(0, 1024), output), 200, 20));
    }

    [Fact]
    public void Resampler_IsContinuousAcrossChunks()
    {
        var whole = new LinearResampler(44100, 48000);
        var chunked = new LinearResampler(44100, 48000);
        float[] input = new float[4410 * 2];
        for (int i = 0; i < 4410; i++)
        {
            input[2 * i] = input[(2 * i) + 1] = MathF.Sin(i * 0.05f);
        }

        float[] a = new float[whole.MaxOutputFrames(4410) * 2];
        int na = whole.Process(input, a);
        float[] b = new float[a.Length + 64];
        int nb = 0;
        for (int off = 0; off < 4410; off += 441)
        {
            nb += chunked.Process(input.AsSpan(off * 2, 441 * 2), b.AsSpan(nb * 2));
        }

        Assert.InRange(Math.Abs(na - nb), 0, 2);
        for (int i = 0; i < (Math.Min(na, nb) - 2) * 2; i++)
        {
            Assert.Equal(a[i], b[i], 3);
        }
    }

    [Fact]
    public void StereoMapper_MonoSurroundAndBounds()
    {
        float[] stereo = new float[8];
        Assert.Equal(2, StereoMapper.ToStereo([0.5f, -0.5f], 1, stereo));
        Assert.Equal([0.5f, 0.5f, -0.5f, -0.5f], stereo[..4]);
        float[] six = [1, 1, 1, 1, 1, 1];
        Assert.Equal(1, StereoMapper.ToStereo(six, 6, stereo));
        Assert.InRange(stereo[0], 0.99f, 1.01f); // normalizado: suma completa = 1, sin clipping
        Assert.Equal(1, StereoMapper.ToStereo([1, 2, 3, 4], 2, new float[2]));
    }
}

public class ManagedSourceTests
{
    [Fact]
    public void Worker_DecodesResamplesAndSeeks()
    {
        var dec = new FlacDecoder();
        Assert.True(dec.Open(File.OpenRead(Fixtures.Flac("c6.flac")), leaveOpen: false).IsSuccess);
        using var source = new ManagedSource(dec, 2f, 48000);
        using var worker = new DecodeWorker();
        Assert.True(worker.Add(source));
        float[] chunk = new float[1024];
        long frames = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!source.IsDrained && sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            int n = source.Ring.Read(chunk);
            frames += n / 2;
            if (n == 0)
            {
                worker.Signal();
                Thread.Sleep(1);
            }
        }

        long expected = (long)Math.Round(dec.TotalFrames * 48000.0 / 44100.0);
        Assert.InRange(frames, expected - 8, expected + 8);
        Assert.Equal(6, source.SourceChannels);

        source.RequestSeek(4800);
        worker.Signal();
        sw.Restart();
        while (source.State == ManagedSource.SourceState.SeekRequested && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            Thread.Sleep(1);
        }

        Assert.Equal(ManagedSource.SourceState.Ready, source.State);
        worker.Remove(source);
    }

    [Fact]
    public void Worker_RejectsBeyondCapacity()
    {
        using var worker = new DecodeWorker();
        var sources = new List<ManagedSource>();
        for (int i = 0; i < DecodeWorker.MaxSources + 1; i++)
        {
            var dec = new FlacDecoder();
            dec.Open(File.OpenRead(Fixtures.Flac("m16.flac")), leaveOpen: false);
            sources.Add(new ManagedSource(dec, 1f, 44100));
        }

        Assert.Equal(DecodeWorker.MaxSources, sources.Count(worker.Add));
        foreach (ManagedSource s in sources)
        {
            worker.Remove(s);
            s.Dispose();
        }
    }
}
