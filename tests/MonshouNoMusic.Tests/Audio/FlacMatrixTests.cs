using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Audio;

/// <summary>
/// Matriz de FLAC diminutos creados con la herramienta oficial. Entre todos cubren cada tipo de subtrama y orden,
/// las cuatro decorrelaciones en cada profundidad de bits, bits sobrantes, y los códigos de cabecera de tamaño y
/// frecuencia. <c>expected.tsv</c> guarda el SHA-256 del PCM original, no el de este decodificador.
/// </summary>
public class FlacMatrixTests
{
    public static TheoryData<string> Files
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string line in File.ReadLines(Fixtures.Get("FlacMatrix", "expected.tsv")))
            {
                data.Add(line);
            }

            return data;
        }
    }

    private static float[] ReadAll(FlacDecoder decoder, int chunk = 1000)
    {
        var samples = new List<float>();
        float[] buffer = new float[chunk * decoder.Channels];
        int n;
        while ((n = decoder.Read(buffer)) > 0)
        {
            samples.AddRange(buffer.AsSpan(0, n));
        }

        return [.. samples];
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void MatchesOriginalPcm_LinearlyAndAfterEverySeek(string line)
    {
        string[] f = line.Split('\t');
        int frames = int.Parse(f[1], CultureInfo.InvariantCulture);
        int channels = int.Parse(f[2], CultureInfo.InvariantCulture);
        using var decoder = new FlacDecoder();
        Assert.True(decoder.Open(File.OpenRead(Fixtures.Get("FlacMatrix", f[0] + ".flac")), leaveOpen: false).IsSuccess);
        Assert.Equal((frames, channels, f[3], f[4]), ((int)decoder.TotalFrames, decoder.Channels,
            decoder.BitsPerSample.ToString(CultureInfo.InvariantCulture), decoder.SampleRate.ToString(CultureInfo.InvariantCulture)));

        float[] all = ReadAll(decoder);
        Assert.Equal(frames * channels, all.Length);
        Assert.Equal(f[5], Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(all.AsSpan()))));
        Assert.Equal(0, decoder.CorruptFrameCount);
        Assert.Equal(frames, decoder.PositionFrames);

        float[] one = new float[channels];
        for (int target = frames - 1; target >= 0; target -= Math.Max(1, frames / 23))
        {
            Assert.True(decoder.SeekToFrame(target).IsSuccess);
            Assert.Equal(target, decoder.PositionFrames);
            Assert.Equal(channels, decoder.Read(one));
            Assert.Equal(all.AsSpan(target * channels, channels).ToArray(), one);
        }
    }
}

/// <summary>FLAC construidos byte a byte: cabeceras inválidas, daños y ficheros grandes sin guardarlos en el repositorio.</summary>
public class FlacStructureTests
{
    /// <summary>Escritor mínimo: tramas VERBATIM mono de 16 bits.</summary>
    private sealed class Writer
    {
        private readonly MemoryStream _stream = new();

        public List<long> FrameOffsets { get; } = [];

        public int Written { get; private set; }

        public static short Sample(long index) => (short)((index * 7919) ^ (index >> 9));

        public Writer Magic()
        {
            _stream.Write("fLaC"u8);
            return this;
        }

        public Writer Block(int type, byte[] body, bool last = false)
        {
            _stream.Write([(byte)(type | (last ? 0x80 : 0)), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length]);
            _stream.Write(body);
            return this;
        }

        public static byte[] StreamInfo(long total, int minBlock, int maxBlock, int rate = 44100, int maxFrame = 0, int bits = 16)
        {
            byte[] b = new byte[34];
            BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)minBlock);
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), (ushort)maxBlock);
            b[7] = (byte)(maxFrame >> 16);
            b[8] = (byte)(maxFrame >> 8);
            b[9] = (byte)maxFrame;
            b[10] = (byte)(rate >> 12);
            b[11] = (byte)(rate >> 4);
            b[12] = (byte)((rate << 4) | ((bits - 1) >> 4));
            b[13] = (byte)(((bits - 1) << 4) | (int)(total >> 32));
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(14), (uint)total);
            return b;
        }

        public static byte[] Utf8Number(ulong v)
        {
            if (v < 0x80)
            {
                return [(byte)v];
            }

            int extra = 1;
            while (extra < 6 && v >= 1UL << ((6 * extra) + (6 - extra)))
            {
                extra++;
            }

            byte[] b = new byte[extra + 1];
            for (int i = extra; i > 0; i--, v >>= 6)
            {
                b[i] = (byte)(0x80 | (v & 0x3F));
            }

            b[0] = (byte)((0xFF00 >> (extra + 1)) | (int)v);
            return b;
        }

        /// <param name="number">Índice de trama, o de muestra con <paramref name="variable"/>.</param>
        public Writer Frame(ulong number, int samples, bool variable = false, byte codes = 0x70, byte tail = 0x08, bool badCrc = false, byte subframe = 0x02)
        {
            FrameOffsets.Add(_stream.Length);
            var f = new List<byte> { 0xFF, (byte)(variable ? 0xF9 : 0xF8), codes, tail };
            f.AddRange(Utf8Number(number));
            f.Add((byte)((samples - 1) >> 8));
            f.Add((byte)(samples - 1));
            f.Add(FlacCrc.Crc8(CollectionsMarshal.AsSpan(f)));
            f.Add(subframe);
            for (int i = 0; i < samples; i++)
            {
                short s = Sample(Written++);
                f.Add((byte)(s >> 8));
                f.Add((byte)s);
            }

            ushort crc = FlacCrc.Crc16(CollectionsMarshal.AsSpan(f));
            f.Add((byte)((crc >> 8) ^ (badCrc ? 1 : 0)));
            f.Add((byte)crc);
            _stream.Write(CollectionsMarshal.AsSpan(f));
            return this;
        }

        public byte[] ToArray() => _stream.ToArray();
    }

    /// <summary>Cuenta los bytes leídos y si se cerró.</summary>
    private sealed class SpyStream(byte[] data) : MemoryStream(data)
    {
        public long BytesRead { get; private set; }

        public bool Closed { get; private set; }

        public bool Seekable { get; init; } = true;

        public override bool CanSeek => Seekable;

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = base.Read(buffer, offset, count);
            BytesRead += n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    private static void AssertSamples(ReadOnlySpan<float> actual, long first)
    {
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.Equal(Writer.Sample(first + i) / 32768f, actual[i]);
        }
    }

    private static byte[] Small(int frames = 4) => Frames(new Writer().Magic().Block(0, Writer.StreamInfo(frames * 100, 100, 100), last: true), frames).ToArray();

    private static Writer Frames(Writer w, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            w.Frame((ulong)i, 100);
        }

        return w;
    }

    private static ErrorCode OpenError(byte[] data)
    {
        using var decoder = new FlacDecoder();
        Result r = decoder.Open(new MemoryStream(data), leaveOpen: false);
        Assert.Equal(r.Error, r.IsFailure ? decoder.LastError : ErrorCode.None);
        return r.Error;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SeekInLargeFile_ReadsOnlyAFraction(bool withTable)
    {
        const int Block = 4096;
        const int Count = 1500;
        var body = Frames(Count);
        byte[] table = new byte[18 * 16];
        for (int i = 0; i < 15; i++)
        {
            BinaryPrimitives.WriteUInt64BigEndian(table.AsSpan(i * 18), (ulong)(i * 100 * Block));
            BinaryPrimitives.WriteUInt64BigEndian(table.AsSpan((i * 18) + 8), (ulong)body.FrameOffsets[i * 100]);
        }

        table.AsSpan(15 * 18, 8).Fill(0xFF); // hueco sin usar
        var head = new Writer().Magic().Block(0, Writer.StreamInfo(Count * Block, Block, Block, maxFrame: 8210), last: !withTable);
        if (withTable)
        {
            head.Block(3, table, last: true);
        }

        var stream = new SpyStream([.. head.ToArray(), .. body.ToArray()]);
        using var decoder = new FlacDecoder();
        Assert.True(decoder.Open(stream, leaveOpen: false).IsSuccess);
        float[] buffer = new float[5000];
        foreach (long target in (long[])[(1400 * Block) + 17, 3, 750 * Block, (100 * Block) - 1, (Count * Block) - 5000, 1])
        {
            long before = stream.BytesRead;
            Assert.True(decoder.SeekToFrame(target).IsSuccess);
            Assert.Equal(target, decoder.PositionFrames);
            Assert.Equal(buffer.Length, decoder.Read(buffer));
            AssertSamples(buffer, target);
            Assert.InRange(stream.BytesRead - before, 0, 1_600_000); // el fichero mide 12 MB
        }

        static Writer Frames(int count)
        {
            var w = new Writer();
            for (int i = 0; i < count; i++)
            {
                w.Frame((ulong)i, Block);
            }

            return w;
        }
    }

    [Fact]
    public void SeekIsClampedToTheFile()
    {
        using var decoder = new FlacDecoder();
        decoder.Open(new MemoryStream(Small()), leaveOpen: false);
        Assert.True(decoder.SeekToFrame(-5).IsSuccess);
        Assert.Equal(0, decoder.PositionFrames);
        Assert.True(decoder.SeekToFrame(400).IsSuccess);
        Assert.Equal(399, decoder.PositionFrames);
        float[] rest = new float[10];
        Assert.Equal(1, decoder.Read(rest));
        AssertSamples(rest.AsSpan(0, 1), 399);
        Assert.Equal(0, decoder.Read(rest));
    }

    [Fact]
    public void LeadingId3v2_IsSkipped()
    {
        byte[] id3 = [.. "ID3"u8, 4, 0, 0, 0, 0, 1, 2, .. new byte[130]];
        using var decoder = new FlacDecoder();
        Assert.True(decoder.Open(new MemoryStream([.. id3, .. Small()]), leaveOpen: false).IsSuccess);
        float[] buffer = new float[400];
        Assert.Equal(400, decoder.Read(buffer));
        AssertSamples(buffer, 0);
        Assert.Equal(140 + 4 + 38, decoder.FirstFrameOffset);
        Assert.Equal(ErrorCode.CorruptFile, OpenError([.. "ID3"u8, 4, 0, 0, 0x80, 0, 0, 0, .. new byte[40]]));
    }

    [Fact]
    public void VariableBlockSize_UsesSampleNumbers()
    {
        var w = new Writer().Magic().Block(0, Writer.StreamInfo(1000, 16, 600), last: true);
        w.Frame(0, 16, variable: true).Frame(16, 600, variable: true).Frame(616, 384, variable: true);
        using var decoder = new FlacDecoder();
        Assert.True(decoder.Open(new MemoryStream(w.ToArray()), leaveOpen: false).IsSuccess);
        float[] buffer = new float[1000];
        Assert.Equal(1000, decoder.Read(buffer));
        AssertSamples(buffer, 0);
        Assert.True(decoder.SeekToFrame(700).IsSuccess);
        Assert.Equal(300, decoder.Read(buffer));
        AssertSamples(buffer.AsSpan(0, 300), 700);
    }

    [Fact]
    public void InvalidMetadata_ReportsTheRightError()
    {
        byte[] ok = Writer.StreamInfo(400, 100, 100);
        Assert.Equal(ErrorCode.None, OpenError(Small()));
        Assert.Equal(ErrorCode.UnsupportedFormat, OpenError([.. "fLaX"u8, .. new byte[60]]));
        Assert.Equal(ErrorCode.CorruptFile, OpenError(new Writer().Magic().Block(1, new byte[8], last: true).ToArray())); // sin STREAMINFO
        Assert.Equal(ErrorCode.CorruptFile, OpenError(new Writer().Magic().Block(0, new byte[33], last: true).ToArray()));
        Assert.Equal(ErrorCode.CorruptFile, OpenError(new Writer().Magic().Block(0, ok).Block(127, [], last: true).ToArray()));
        Assert.Equal(ErrorCode.CorruptFile, OpenError(new Writer().Magic().Block(0, Writer.StreamInfo(1, 16, 16, rate: 0), last: true).ToArray()));
        Assert.Equal(ErrorCode.CorruptFile, OpenError(new Writer().Magic().Block(0, Writer.StreamInfo(1, 16, 16, bits: 3), last: true).ToArray()));
        Assert.Equal(ErrorCode.None, OpenError(new Writer().Magic().Block(0, Writer.StreamInfo(1, 16, 16, bits: 4), last: true).ToArray()));
        Assert.Equal(ErrorCode.TruncatedFile, OpenError([.. "fLaC"u8, 0, 0, 0, 34, 1, 2, 3]));
        Assert.Equal(ErrorCode.TruncatedFile, OpenError([.. "fLaC"u8, 0]));
        Assert.Equal(ErrorCode.TruncatedFile, OpenError([.. "fLaC"u8, 1, 1, 0, 0, .. new byte[200]])); // bloque de 64 KB en 200 bytes
    }

    [Theory]
    [InlineData(0x00, 0x08, 0x02)] // tamaño de bloque reservado
    [InlineData(0x7F, 0x08, 0x02)] // frecuencia inválida
    [InlineData(0x70, 0xB8, 0x02)] // canales reservados
    [InlineData(0x70, 0x06, 0x02)] // profundidad reservada
    [InlineData(0x70, 0x09, 0x02)] // bit reservado
    [InlineData(0x70, 0x0C, 0x02)] // 24 bits en un fichero de 16
    [InlineData(0x78, 0x08, 0x02)] // 32 kHz en un fichero de 44,1
    [InlineData(0x70, 0x18, 0x02)] // estéreo en un fichero mono
    [InlineData(0x70, 0x08, 0x82)] // relleno de subtrama distinto de 0
    [InlineData(0x70, 0x08, 0x04)] // tipo de subtrama reservado
    [InlineData(0x70, 0x08, 0x1A)] // orden fijo 5
    public void InvalidFrame_IsSkippedAndTheRestPlays(int codes, int tail, int subframe)
    {
        var w = new Writer().Magic().Block(0, Writer.StreamInfo(300, 100, 100), last: true);
        w.Frame(0, 100).Frame(1, 100, codes: (byte)codes, tail: (byte)tail, subframe: (byte)subframe).Frame(2, 100);
        using var decoder = new FlacDecoder();
        Assert.True(decoder.Open(new MemoryStream(w.ToArray()), leaveOpen: false).IsSuccess);
        float[] buffer = new float[400];
        Assert.Equal(200, decoder.Read(buffer));
        AssertSamples(buffer.AsSpan(0, 100), 0);
        AssertSamples(buffer.AsSpan(100, 100), 200);
    }

    [Fact]
    public void ManyCorruptFrames_GiveUpInsteadOfScanningForever()
    {
        var w = new Writer().Magic().Block(0, Writer.StreamInfo(60_000, 100, 100), last: true).Frame(0, 100);
        for (int i = 1; i < 600; i++)
        {
            w.Frame((ulong)i, 100, badCrc: true);
        }

        using var decoder = new FlacDecoder();
        decoder.Open(new MemoryStream(w.ToArray()), leaveOpen: false);
        float[] buffer = new float[200];
        Assert.Equal(100, decoder.Read(buffer));
        Assert.Equal(-1, decoder.Read(buffer));
        Assert.Equal(ErrorCode.CorruptFile, decoder.LastError);
        Assert.InRange(decoder.CorruptFrameCount, 257, 598);
        Assert.True(decoder.SeekToFrame(30_000).IsFailure);
    }

    [Fact]
    public void StreamOwnership_IsRespected()
    {
        var mine = new SpyStream(Small());
        var decoder = new FlacDecoder();
        decoder.Open(mine, leaveOpen: true);
        decoder.Dispose();
        decoder.Dispose();
        Assert.False(mine.Closed);
        Assert.Equal(-1, decoder.Read(new float[4]));

        var theirs = new SpyStream(Small());
        decoder = new FlacDecoder();
        decoder.Open(theirs, leaveOpen: false);
        decoder.Dispose();
        Assert.True(theirs.Closed);

        var broken = new SpyStream([1, 2, 3, 4, 5]);
        using var failed = new FlacDecoder();
        Assert.True(failed.Open(broken, leaveOpen: false).IsFailure);
        Assert.True(broken.Closed);

        using var unseekable = new FlacDecoder();
        Assert.Equal(ErrorCode.NotSupported, unseekable.Open(new SpyStream(Small()) { Seekable = false }, leaveOpen: false).Error);
        Assert.Throws<ArgumentNullException>(() => unseekable.Open(null!, false));
    }

    [Fact]
    public void UnknownLength_IsReportedAsMinusOne()
    {
        var w = Frames(new Writer().Magic().Block(0, Writer.StreamInfo(0, 100, 100), last: true), 2);
        using var decoder = new FlacDecoder();
        decoder.Open(new MemoryStream(w.ToArray()), leaveOpen: false);
        Assert.Equal(-1, decoder.TotalFrames);
        Assert.True(decoder.SeekToFrame(150).IsSuccess);
        float[] buffer = new float[100];
        Assert.Equal(50, decoder.Read(buffer));
        AssertSamples(buffer.AsSpan(0, 50), 150);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x7FUL)]
    [InlineData(0x80UL)]
    [InlineData(0x7FFUL)]
    [InlineData(0x800UL)]
    [InlineData(0xFFFFUL)]
    [InlineData(0x1FFFFFUL)]
    [InlineData(0x3FFFFFFUL)]
    [InlineData(0x7FFFFFFFUL)]
    [InlineData(0xFFFFFFFFFUL)]
    public void BitReader_FrameNumbersOfEveryLength(ulong value)
    {
        byte[] encoded = Writer.Utf8Number(value);
        var reader = new FlacBitReader([.. encoded, 0xA5]);
        Assert.True(reader.TryReadUtf8Number(out ulong read));
        Assert.Equal(value, read);
        Assert.Equal(0xA5u, reader.ReadBits(8));
        if (encoded.Length > 1)
        {
            encoded[^1] = 0x40; // byte de continuación inválido
            var bad = new FlacBitReader(encoded);
            Assert.False(bad.TryReadUtf8Number(out _));
        }

        var invalid = new FlacBitReader([0xFF, 0x80, 0x80]);
        Assert.False(invalid.TryReadUtf8Number(out _));
    }

    [Fact]
    public void BitReader_UnaryRiceAndWideValues()
    {
        byte[] data = new byte[40];
        data[20] = 0x10; // 163 ceros y un uno
        data[21] = 0b1010_0000;
        var reader = new FlacBitReader(data);
        Assert.Equal(163u, reader.ReadUnary());
        Assert.Equal(164, reader.BitPosition);
        Assert.False(reader.IsByteAligned);
        reader.AlignToByte();
        Assert.Equal(168, reader.BitPosition);
        Assert.Equal(21, reader.BytesConsumed);
        Assert.False(reader.Overrun);
        Assert.Equal((0u, 1u), (reader.ReadUnary(), reader.ReadUnary()));
        reader.ReadUnary(); // solo quedan ceros
        Assert.True(reader.Overrun);

        // Rice con k = 3 (zigzag), incluido un cociente de 250 ceros.
        byte[] encoded = Convert.FromHexString("89ABC0048000000000000000000000000000000000000000000000000000000000000010");
        var rice = new FlacBitReader(encoded);
        foreach (int expected in (int[])[0, -1, 1, -2, 2, -37, 1000])
        {
            Assert.Equal(expected, rice.ReadRice(3));
        }

        Assert.Equal(287, rice.BitPosition);

        var wide = new FlacBitReader([0x80, 0, 0, 0, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        Assert.Equal(-(1L << 32), wide.ReadSignedBits64(33));
        Assert.Equal((1UL << 47) - 1, wide.ReadBits64(47));
    }
}
