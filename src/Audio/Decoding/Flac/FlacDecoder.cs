using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Audio.Decoding.Flac;

/// <summary>
/// Decodificador FLAC en C# puro (sin binarios nativos), streaming y Zero-GC durante la
/// decodificación: todos los buffers se reservan al abrir el fichero.
/// <list type="bullet">
/// <item>Subtramas CONSTANT, VERBATIM, FIXED (orden 0–4) y LPC (orden 1–32), wasted bits.</item>
/// <item>Residuo Rice / Rice2 con particiones y códigos de escape.</item>
/// <item>Decorrelación estéreo left/side, side/right y mid/side. 4–32 bits, hasta 8 canales.</item>
/// <item>Verificación CRC-8 de cabecera y CRC-16 de trama. Una trama corrupta se sustituye por
/// silencio y se resincroniza con la siguiente (el audio nunca se detiene por un error puntual).</item>
/// <item>Búsqueda con SEEKTABLE si existe, o bisección por bytes + decodificación hacia delante.</item>
/// </list>
/// Hilos: una instancia se usa desde un único hilo (el <see cref="DecodeWorker"/>).
/// </summary>
public sealed class FlacDecoder : IAudioDecoder
{
    private const int MaxChannels = 8;
    private const int MaxLpcOrder = 32;
    private const int MinInputBuffer = 64 * 1024;

    /// <summary>Tramas corruptas seguidas antes de rendirse: cada una cuesta una decodificación completa.</summary>
    private const int MaxConsecutiveCorruptFrames = 256;

#if FUZZING
    // Solo en tests/MonshouNoMusic.FuzzTargets: sin los CRC el fuzzer llega a predictores y residuos.
    private const bool VerifyChecksums = false;

    /// <summary>Trama aceptada (desplazamiento en el fichero, bytes de cabecera, bytes hasta el CRC-16).</summary>
    public Action<long, int, int>? FrameAccepted { get; set; }
#else
    private const bool VerifyChecksums = true;
#endif

    private static readonly int[] s_sampleRates = [0, 88200, 176400, 192000, 8000, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
    private static readonly int[] s_sampleSizes = [0, 8, 12, 0, 16, 20, 24, 32];

    private Stream? _stream;
    private bool _leaveOpen;
    private byte[] _input = [];
    private int _inputStart;
    private int _inputEnd;
    private long _inputStreamPos; // posición en el stream del byte _input[_inputEnd]
    private bool _streamEof;

    private int[][] _channelBuffers = [];

    /// <summary>
    /// Canal "side" de 33 bits: solo existe en estéreo de 32 bits, donde la diferencia entre canales no cabe
    /// en un <see cref="int"/>. En el resto de ficheros está vacío.
    /// </summary>
    private long[] _wideSide = [];
    private int[] _qlpCoefs = new int[MaxLpcOrder];
    private float[] _scales = new float[33];

    private int _frameBlockSize;
    private int _frameReadIndex;
    private int _frameChannels;
    private long _frameFirstSample;
    private long _lastFrameOffset;

    private long _firstFrameOffset;
    private long _streamLength;
    private FlacSeekPoint[] _seekPoints = [];
    private int _corruptFrames;

    public FlacStreamInfo StreamInfo { get; private set; }

    public AudioFormat Format => AudioFormat.Flac;

    public int SampleRate => StreamInfo.SampleRate;

    public int Channels => StreamInfo.Channels;

    public int BitsPerSample => StreamInfo.BitsPerSample;

    public long TotalFrames => StreamInfo.TotalSamples > 0 ? StreamInfo.TotalSamples : -1;

    public long PositionFrames => _frameFirstSample + _frameReadIndex;

    public ErrorCode LastError { get; private set; }

    /// <summary>Tramas descartadas por CRC inválido desde la apertura.</summary>
    public int CorruptFrameCount => _corruptFrames;

    /// <summary>Desplazamiento en bytes de la primera trama de audio.</summary>
    public long FirstFrameOffset => _firstFrameOffset;

    public Result Open(Stream stream, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            return Fail(ErrorCode.NotSupported, "El stream FLAC debe permitir lectura y búsqueda.");
        }

        _stream = stream;
        _leaveOpen = leaveOpen;
        _streamLength = stream.Length;
        try
        {
            Result header = ReadMetadata();
            if (header.IsFailure)
            {
                ReleaseStreamAfterFailedOpen();
                return header;
            }
        }
        catch (EndOfStreamException ex)
        {
            ReleaseStreamAfterFailedOpen();
            return Fail(ErrorCode.TruncatedFile, ex.Message);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            ReleaseStreamAfterFailedOpen();
            return Fail(AtomicFile.MapException(ex), ex.Message);
        }

        FlacStreamInfo info = StreamInfo;
        int maxBlock = Math.Max(info.MaxBlockSize, 4608);
        _channelBuffers = new int[info.Channels][];
        for (int c = 0; c < info.Channels; c++)
        {
            _channelBuffers[c] = new int[Math.Max(maxBlock, 65535)];
        }

        _wideSide = info is { Channels: 2, BitsPerSample: 32 } ? new long[_channelBuffers[0].Length] : [];

        // Peor caso de trama (VERBATIM): bloque * canales * bps / 8 + cabeceras.
        long worstFrame = info.MaxFrameSize > 0
            ? info.MaxFrameSize + 64L
            : ((long)Math.Max(maxBlock, 65535) * info.Channels * (info.BitsPerSample + 1) / 8) + 1024;
        int inputSize = (int)Math.Clamp(worstFrame * 2, MinInputBuffer, 8L * 1024 * 1024);
        _input = ArrayPool<byte>.Shared.Rent(inputSize);

        for (int bits = 1; bits <= 32; bits++)
        {
            _scales[bits] = 1f / (1L << (bits - 1));
        }

        SeekStreamTo(_firstFrameOffset);
        LastError = ErrorCode.None;
        return Result.Ok;
    }

    /// <summary>
    /// Tras un <see cref="Open"/> fallido el decodificador vuelve al estado "sin abrir" (Read/Seek
    /// devuelven error) y, si era suyo, cierra el stream para no filtrar el descriptor.
    /// </summary>
    private void ReleaseStreamAfterFailedOpen()
    {
        if (!_leaveOpen)
        {
            _stream?.Dispose();
        }

        _stream = null;
        StreamInfo = default;
    }

    public int Read(Span<float> interleaved)
    {
        int channels = StreamInfo.Channels;
        if (_stream is null || channels <= 0)
        {
            // Sin abrir, o Open falló (cabecera inválida): nunca dividir por 0 canales.
            LastError = ErrorCode.InvalidState;
            return -1;
        }

        int framesWanted = interleaved.Length / channels;
        int written = 0;
        while (written < framesWanted)
        {
            if (_frameReadIndex >= _frameBlockSize)
            {
                FrameStatus status = DecodeNextFrame();
                if (status == FrameStatus.EndOfStream)
                {
                    break;
                }

                if (status == FrameStatus.Fatal)
                {
                    return written > 0 ? written * channels : -1;
                }

            }

            int available = _frameBlockSize - _frameReadIndex;
            int count = Math.Min(available, framesWanted - written);
            CopyToInterleaved(interleaved.Slice(written * channels, count * channels), _frameReadIndex, count);
            _frameReadIndex += count;
            written += count;
        }

        return written * channels;
    }

    public Result SeekToFrame(long frame)
    {
        if (_stream is null)
        {
            return Fail(ErrorCode.InvalidState, null);
        }

        if (frame < 0)
        {
            frame = 0;
        }

        long total = StreamInfo.TotalSamples;
        if (total > 0 && frame >= total)
        {
            frame = total - 1;
        }

        try
        {
            long startOffset = _firstFrameOffset;
            long startSample = 0;

            // 1) SEEKTABLE: punto más cercano anterior.
            for (int i = 0; i < _seekPoints.Length; i++)
            {
                FlacSeekPoint p = _seekPoints[i];
                if (p.SampleNumber > frame)
                {
                    break;
                }

                startOffset = _firstFrameOffset + p.ByteOffset;
                startSample = p.SampleNumber;
            }

            // 2) Sin tabla útil: bisección por bytes usando la cabecera de trama.
            if (startSample == 0 && frame > 0 && total > 0)
            {
                (startOffset, startSample) = BisectForSample(frame);
            }

            SeekStreamTo(startOffset);
            _frameBlockSize = 0;
            _frameReadIndex = 0;

            // 3) Decodificar hacia delante hasta la trama que contiene el objetivo.
            while (true)
            {
                FrameStatus status = DecodeNextFrame();
                if (status != FrameStatus.Ok)
                {
                    return status == FrameStatus.EndOfStream ? Result.Ok : Fail(LastError, "Búsqueda FLAC fallida.");
                }

                if (_frameFirstSample + _frameBlockSize > frame)
                {
                    _frameReadIndex = (int)Math.Max(0, frame - _frameFirstSample);
                    return Result.Ok;
                }
            }
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }

    public void Dispose()
    {
        if (!_leaveOpen)
        {
            _stream?.Dispose();
        }

        _stream = null;
        if (_input.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_input);
            _input = [];
        }
    }

    private Result ReadMetadata()
    {
        Stream s = _stream!;
        Span<byte> header = stackalloc byte[10];
        s.Position = 0;
        s.ReadExactly(header[..4]);

        // FLAC con ID3v2 antepuesto (no estándar pero frecuente).
        if (header[0] == 'I' && header[1] == 'D' && header[2] == '3')
        {
            s.ReadExactly(header[4..10]);
            if (!AudioFormatSniffer.TryGetId3v2Length(header, out int id3Length))
            {
                return Fail(ErrorCode.CorruptFile, "Cabecera ID3v2 inválida.");
            }

            s.Position = id3Length;
            s.ReadExactly(header[..4]);
        }

        if (!header[..4].SequenceEqual("fLaC"u8))
        {
            return Fail(ErrorCode.UnsupportedFormat, "No es un fichero FLAC.");
        }

        bool sawStreamInfo = false;
        bool last = false;
        Span<byte> blockHeader = stackalloc byte[4];
        Span<byte> streamInfo = stackalloc byte[34];
        Span<byte> entry = stackalloc byte[18];
        var seekPoints = new List<FlacSeekPoint>();
        while (!last)
        {
            s.ReadExactly(blockHeader);
            last = (blockHeader[0] & 0x80) != 0;
            int type = blockHeader[0] & 0x7F;
            int length = (blockHeader[1] << 16) | (blockHeader[2] << 8) | blockHeader[3];
            long next = s.Position + length;
            if (next > _streamLength)
            {
                return Fail(ErrorCode.TruncatedFile, "Bloque de metadatos FLAC truncado.");
            }

            if (type == 0)
            {
                if (length < 34)
                {
                    return Fail(ErrorCode.CorruptFile, "STREAMINFO inválido.");
                }

                s.ReadExactly(streamInfo);
                StreamInfo = ParseStreamInfo(streamInfo);
                sawStreamInfo = true;
            }
            else if (type == 3)
            {
                int count = length / 18;
                for (int i = 0; i < count; i++)
                {
                    s.ReadExactly(entry);
                    ulong sample = BinaryPrimitives.ReadUInt64BigEndian(entry);
                    if (sample == ulong.MaxValue)
                    {
                        continue; // placeholder
                    }

                    seekPoints.Add(new FlacSeekPoint((long)sample, (long)BinaryPrimitives.ReadUInt64BigEndian(entry[8..]), BinaryPrimitives.ReadUInt16BigEndian(entry[16..])));
                }
            }
            else if (type == 127)
            {
                return Fail(ErrorCode.CorruptFile, "Tipo de bloque de metadatos inválido.");
            }

            s.Position = next;
        }

        if (!sawStreamInfo)
        {
            return Fail(ErrorCode.CorruptFile, "Falta STREAMINFO.");
        }

        FlacStreamInfo si = StreamInfo;
        if (si.SampleRate <= 0 || si.Channels is < 1 or > MaxChannels || si.BitsPerSample is < 4 or > 32)
        {
            return Fail(ErrorCode.CorruptFile, "STREAMINFO con valores fuera de rango.");
        }

        seekPoints.Sort(static (a, b) => a.SampleNumber.CompareTo(b.SampleNumber));
        _seekPoints = [.. seekPoints];
        _firstFrameOffset = s.Position;
        return Result.Ok;
    }

    private static FlacStreamInfo ParseStreamInfo(ReadOnlySpan<byte> b)
    {
        int minBlock = BinaryPrimitives.ReadUInt16BigEndian(b);
        int maxBlock = BinaryPrimitives.ReadUInt16BigEndian(b[2..]);
        int minFrame = (b[4] << 16) | (b[5] << 8) | b[6];
        int maxFrame = (b[7] << 16) | (b[8] << 8) | b[9];
        int sampleRate = (b[10] << 12) | (b[11] << 4) | (b[12] >> 4);
        int channels = ((b[12] >> 1) & 0x7) + 1;
        int bps = (((b[12] & 1) << 4) | (b[13] >> 4)) + 1;
        long total = ((long)(b[13] & 0x0F) << 32) | BinaryPrimitives.ReadUInt32BigEndian(b[14..]);
        return new FlacStreamInfo(minBlock, maxBlock, minFrame, maxFrame, sampleRate, channels, bps, total);
    }

    private enum FrameStatus : byte
    {
        Ok,
        EndOfStream,
        Fatal,
    }

    /// <summary>Decodifica la siguiente trama válida en los buffers por canal.</summary>
    private FrameStatus DecodeNextFrame()
    {
        int guard = 0;
        int corrupt = 0;
        while (true)
        {
            if (++guard > 4096 || corrupt > MaxConsecutiveCorruptFrames)
            {
                LastError = ErrorCode.CorruptFile;
                return FrameStatus.Fatal;
            }

            if (!FindSync(out int syncPos))
            {
                return FrameStatus.EndOfStream;
            }

            _inputStart = syncPos;
            _lastFrameOffset = _inputStreamPos - (_inputEnd - _inputStart);
            EnsureInput(_input.Length);
            ReadOnlySpan<byte> data = _input.AsSpan(_inputStart, _inputEnd - _inputStart);
            int frameBytes = TryDecodeFrame(data);
            if (frameBytes > 0)
            {
                _inputStart += frameBytes;
                _frameReadIndex = 0;
                return FrameStatus.Ok;
            }

            // Trama inválida: avanzar un byte y resincronizar.
            if (frameBytes == -2)
            {
                corrupt++;
                _corruptFrames++;
                if (_corruptFrames <= 8)
                {
                    Logger.Log(LogLevel.Warning, LogCategory.Decoder, $"FLAC: trama corrupta en byte {_inputStreamPos - (_inputEnd - _inputStart)}, resincronizando");
                }
            }

            _inputStart++;
        }
    }

    /// <summary>Busca el código de sincronía 0xFFF8/0xFFF9 desde <see cref="_inputStart"/>.</summary>
    private bool FindSync(out int position)
    {
        while (true)
        {
            EnsureInput(2);
            if (_inputEnd - _inputStart < 2)
            {
                position = -1;
                return false;
            }

            ReadOnlySpan<byte> window = _input.AsSpan(_inputStart, _inputEnd - _inputStart);
            int i = 0;
            while (true)
            {
                int idx = window[i..].IndexOf((byte)0xFF);
                if (idx < 0 || i + idx + 1 >= window.Length)
                {
                    // Conservar el último 0xFF por si la sincronía cruza el límite del buffer.
                    int keep = idx >= 0 ? 1 : 0;
                    _inputStart = _inputEnd - keep;
                    if (_streamEof)
                    {
                        position = -1;
                        return false;
                    }

                    break;
                }

                i += idx;
                if ((window[i + 1] & 0xFE) == 0xF8)
                {
                    position = _inputStart + i;
                    return true;
                }

                i++;
            }
        }
    }

    /// <returns>Bytes de la trama; -1 si no es una cabecera válida; -2 si la trama falla el CRC.</returns>
    private int TryDecodeFrame(ReadOnlySpan<byte> data)
    {
        var br = new FlacBitReader(data);
        if (br.ReadBits(15) != 0x7FFC)
        {
            return -1;
        }

        bool variableBlocking = br.ReadBit();
        int blockSizeCode = (int)br.ReadBits(4);
        int sampleRateCode = (int)br.ReadBits(4);
        int channelAssignment = (int)br.ReadBits(4);
        int sampleSizeCode = (int)br.ReadBits(3);
        if (br.ReadBit() || blockSizeCode == 0 || sampleRateCode == 15 || channelAssignment > 10 || sampleSizeCode == 3)
        {
            return -1;
        }

        if (!br.TryReadUtf8Number(out ulong number))
        {
            return -1;
        }

        int blockSize = blockSizeCode switch
        {
            1 => 192,
            >= 2 and <= 5 => 576 << (blockSizeCode - 2),
            6 => (int)br.ReadBits(8) + 1,
            7 => (int)br.ReadBits(16) + 1,
            _ => 256 << (blockSizeCode - 8),
        };

        int sampleRate = sampleRateCode switch
        {
            0 => StreamInfo.SampleRate,
            12 => (int)br.ReadBits(8) * 1000,
            13 => (int)br.ReadBits(16),
            14 => (int)br.ReadBits(16) * 10,
            _ => s_sampleRates[sampleRateCode],
        };

        int bps = sampleSizeCode == 0 ? StreamInfo.BitsPerSample : s_sampleSizes[sampleSizeCode];
        int channels = channelAssignment <= 7 ? channelAssignment + 1 : 2;
        if (channels != StreamInfo.Channels || bps != StreamInfo.BitsPerSample || sampleRate != StreamInfo.SampleRate)
        {
            return -1; // Falsa sincronía (o stream con parámetros cambiantes, no soportado).
        }

        if (blockSize > _channelBuffers[0].Length)
        {
            return -1;
        }

        int headerBytes = br.BytesConsumed;
        byte crc8 = (byte)br.ReadBits(8);
        if (data.Length < headerBytes + 1 || (VerifyChecksums && FlacCrc.Crc8(data[..headerBytes]) != crc8))
        {
            return -1;
        }

        // Bloque fijo: el número es el índice de trama; todas las tramas salvo la última miden MaxBlockSize.
        int fixedBlock = StreamInfo.MaxBlockSize > 0 && StreamInfo.MinBlockSize == StreamInfo.MaxBlockSize ? StreamInfo.MaxBlockSize : blockSize;
        long firstSample = variableBlocking ? (long)number : (long)number * fixedBlock;

        for (int ch = 0; ch < channels; ch++)
        {
            int subBps = bps;
            if ((channelAssignment == 8 && ch == 1) || (channelAssignment == 9 && ch == 0) || (channelAssignment == 10 && ch == 1))
            {
                subBps++; // canal "side"
            }

            Span<int> samples = _channelBuffers[ch].AsSpan(0, blockSize);
            bool decoded = subBps > 32
                ? DecodeWideSubframe(ref br, _wideSide.AsSpan(0, blockSize), samples, subBps)
                : DecodeSubframe(ref br, samples, subBps);
            if (!decoded)
            {
                return -2;
            }
        }

        br.AlignToByte();
        int crcBytes = br.BytesConsumed;
        ushort crc16 = (ushort)br.ReadBits(16);
        if (br.Overrun || crcBytes + 2 > data.Length)
        {
            return _streamEof ? -2 : -1;
        }

        if (VerifyChecksums && FlacCrc.Crc16(data[..crcBytes]) != crc16)
        {
            return -2;
        }

#if FUZZING
        FrameAccepted?.Invoke(_lastFrameOffset, headerBytes, crcBytes);
#endif

        if (bps == 32 && channelAssignment >= 8)
        {
            if (!DecorrelateWide(channelAssignment, blockSize))
            {
                return -2;
            }
        }
        else
        {
            Decorrelate(channelAssignment, blockSize);
            for (int ch = 0; ch < channels; ch++)
            {
                if (!FitsIn(_channelBuffers[ch].AsSpan(0, blockSize), bps))
                {
                    return -2;
                }
            }
        }

        _frameBlockSize = blockSize;
        _frameChannels = channels;
        _frameFirstSample = firstSample;
        return crcBytes + 2;
    }

    private bool DecodeSubframe(ref FlacBitReader br, Span<int> output, int bps)
    {
        if (br.ReadBit())
        {
            return false; // bit de relleno debe ser 0
        }

        int type = (int)br.ReadBits(6);
        int wasted = 0;
        if (br.ReadBit())
        {
            wasted = (int)br.ReadUnary() + 1;
            bps -= wasted;
            if (bps <= 0)
            {
                return false;
            }
        }

        bool ok;
        if (type == 0)
        {
            int value = br.ReadSignedBits(bps);
            output.Fill(value);
            ok = true;
        }
        else if (type == 1)
        {
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = br.ReadSignedBits(bps);
            }

            ok = true;
        }
        else if (type is >= 8 and <= 12)
        {
            ok = DecodeFixed(ref br, output, bps, type & 7);
        }
        else if (type >= 32)
        {
            ok = DecodeLpc(ref br, output, bps, (type & 31) + 1);
        }
        else
        {
            return false;
        }

        if (ok && wasted > 0)
        {
            for (int i = 0; i < output.Length; i++)
            {
                output[i] <<= wasted;
            }
        }

        return ok && !br.Overrun;
    }

    /// <summary>
    /// Subtrama de más de 32 bits. El residuo siempre cabe en 32 (se lee en <paramref name="residual"/>); los
    /// valores reconstruidos no, y van a <paramref name="output"/>.
    /// </summary>
    private bool DecodeWideSubframe(ref FlacBitReader br, Span<long> output, Span<int> residual, int bps)
    {
        if (br.ReadBit())
        {
            return false;
        }

        int type = (int)br.ReadBits(6);
        int wasted = 0;
        if (br.ReadBit())
        {
            wasted = (int)br.ReadUnary() + 1;
            if (wasted >= bps)
            {
                return false;
            }

            bps -= wasted;
        }

        if (type == 0)
        {
            output.Fill(br.ReadSignedBits64(bps));
        }
        else if (type == 1)
        {
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = br.ReadSignedBits64(bps);
            }
        }
        else if (type is (>= 8 and <= 12) or >= 32)
        {
            bool isFixed = type < 32;
            int order = isFixed ? type & 7 : (type & 31) + 1;
            if (order > output.Length)
            {
                return false;
            }

            for (int i = 0; i < order; i++)
            {
                output[i] = br.ReadSignedBits64(bps);
            }

            int shift = 0;
            Span<int> coefs = _qlpCoefs.AsSpan(0, order);
            if (isFixed)
            {
                FixedCoefficients(order).CopyTo(coefs);
            }
            else if (!ReadLpcParameters(ref br, coefs, out shift))
            {
                return false;
            }

            if (!DecodeResidual(ref br, residual, order))
            {
                return false;
            }

            for (int i = order; i < output.Length; i++)
            {
                long sum = 0;
                for (int j = 0; j < order; j++)
                {
                    sum += coefs[j] * output[i - j - 1];
                }

                output[i] = residual[i] + (sum >> shift);
            }
        }
        else
        {
            return false;
        }

        if (wasted > 0)
        {
            for (int i = 0; i < output.Length; i++)
            {
                output[i] <<= wasted;
            }
        }

        return !br.Overrun;
    }

    /// <summary>Predictores fijos de orden 0–4 escritos como coeficientes LPC con desplazamiento 0.</summary>
    private static ReadOnlySpan<int> FixedCoefficients(int order) => order switch
    {
        1 => [1],
        2 => [2, -1],
        3 => [3, -3, 1],
        4 => [4, -6, 4, -1],
        _ => [],
    };

    private static bool DecodeFixed(ref FlacBitReader br, Span<int> output, int bps, int order)
    {
        if (order > output.Length)
        {
            return false;
        }

        for (int i = 0; i < order; i++)
        {
            output[i] = br.ReadSignedBits(bps);
        }

        if (!DecodeResidual(ref br, output, order))
        {
            return false;
        }

        switch (order)
        {
            case 1:
                for (int i = 1; i < output.Length; i++)
                {
                    output[i] += output[i - 1];
                }

                break;
            case 2:
                for (int i = 2; i < output.Length; i++)
                {
                    output[i] += (2 * output[i - 1]) - output[i - 2];
                }

                break;
            case 3:
                for (int i = 3; i < output.Length; i++)
                {
                    output[i] += (3 * output[i - 1]) - (3 * output[i - 2]) + output[i - 3];
                }

                break;
            case 4:
                for (int i = 4; i < output.Length; i++)
                {
                    output[i] += (4 * output[i - 1]) - (6 * output[i - 2]) + (4 * output[i - 3]) - output[i - 4];
                }

                break;
        }

        return true;
    }

    private bool DecodeLpc(ref FlacBitReader br, Span<int> output, int bps, int order)
    {
        if (order > output.Length)
        {
            return false;
        }

        for (int i = 0; i < order; i++)
        {
            output[i] = br.ReadSignedBits(bps);
        }

        Span<int> coefs = _qlpCoefs.AsSpan(0, order);
        if (!ReadLpcParameters(ref br, coefs, out int shift))
        {
            return false;
        }

        if (!DecodeResidual(ref br, output, order))
        {
            return false;
        }

        // Predicción con acumulador de 64 bits (seguro para 24/32 bits).
        for (int i = order; i < output.Length; i++)
        {
            long sum = 0;
            for (int j = 0; j < order; j++)
            {
                sum += (long)coefs[j] * output[i - j - 1];
            }

            output[i] += (int)(sum >> shift);
        }

        return true;
    }

    /// <summary>Precisión, desplazamiento y coeficientes cuantizados de una subtrama LPC.</summary>
    private static bool ReadLpcParameters(ref FlacBitReader br, Span<int> coefs, out int shift)
    {
        shift = 0;
        int precision = (int)br.ReadBits(4) + 1;
        if (precision == 16)
        {
            return false; // valor reservado (1111)
        }

        shift = br.ReadSignedBits(5);
        if (shift < 0)
        {
            return false;
        }

        for (int i = 0; i < coefs.Length; i++)
        {
            coefs[i] = br.ReadSignedBits(precision);
        }

        return true;
    }

    private static bool DecodeResidual(ref FlacBitReader br, Span<int> output, int predictorOrder)
    {
        int method = (int)br.ReadBits(2);
        if (method > 1)
        {
            return false;
        }

        int paramBits = method == 0 ? 4 : 5;
        int escape = method == 0 ? 15 : 31;
        int partitionOrder = (int)br.ReadBits(4);
        int partitions = 1 << partitionOrder;
        int blockSize = output.Length;
        if ((blockSize >> partitionOrder) < predictorOrder || (blockSize & (partitions - 1)) != 0)
        {
            return false;
        }

        int sample = predictorOrder;
        for (int p = 0; p < partitions; p++)
        {
            int count = (blockSize >> partitionOrder) - (p == 0 ? predictorOrder : 0);
            int param = (int)br.ReadBits(paramBits);
            if (param == escape)
            {
                int rawBits = (int)br.ReadBits(5);
                for (int i = 0; i < count; i++)
                {
                    output[sample++] = br.ReadSignedBits(rawBits);
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    output[sample++] = br.ReadRice(param);
                }
            }

            if (br.Overrun)
            {
                return false;
            }
        }

        return true;
    }

    private void Decorrelate(int assignment, int blockSize)
    {
        if (assignment < 8)
        {
            return;
        }

        Span<int> a = _channelBuffers[0].AsSpan(0, blockSize);
        Span<int> b = _channelBuffers[1].AsSpan(0, blockSize);
        switch (assignment)
        {
            case 8: // left/side
                for (int i = 0; i < blockSize; i++)
                {
                    b[i] = a[i] - b[i];
                }

                break;
            case 9: // side/right
                for (int i = 0; i < blockSize; i++)
                {
                    a[i] += b[i];
                }

                break;
            case 10: // mid/side
                for (int i = 0; i < blockSize; i++)
                {
                    int side = b[i];
                    int mid = (a[i] << 1) | (side & 1);
                    a[i] = (mid + side) >> 1;
                    b[i] = (mid - side) >> 1;
                }

                break;
        }
    }

    /// <summary>
    /// Un fichero manipulado puede tener los CRC bien y predictores que se disparan: sin esta comprobación sonarían
    /// muestras miles de veces por encima del máximo. La trama se trata como corrupta.
    /// </summary>
    private static bool FitsIn(ReadOnlySpan<int> samples, int bits)
    {
        int excess = 0;
        foreach (int s in samples)
        {
            excess |= s ^ (s >> 31); // magnitud: los bits por encima de (bits - 1) deben ser cero
        }

        return excess >> (bits - 1) == 0;
    }

    /// <summary>
    /// Como <see cref="Decorrelate"/>, con el canal "side" de 33 bits de <see cref="_wideSide"/>. Devuelve
    /// <c>false</c> si algún resultado no cabe en 32 bits.
    /// </summary>
    private bool DecorrelateWide(int assignment, int blockSize)
    {
        Span<int> a = _channelBuffers[0].AsSpan(0, blockSize);
        Span<int> b = _channelBuffers[1].AsSpan(0, blockSize);
        ReadOnlySpan<long> side = _wideSide.AsSpan(0, blockSize);
        for (int i = 0; i < blockSize; i++)
        {
            long left;
            long right;
            switch (assignment)
            {
                case 8: // left/side
                    left = a[i];
                    right = left - side[i];
                    break;
                case 9: // side/right
                    right = b[i];
                    left = side[i] + right;
                    break;
                default: // mid/side
                    long mid = ((long)a[i] << 1) | (side[i] & 1);
                    left = (mid + side[i]) >> 1;
                    right = (mid - side[i]) >> 1;
                    break;
            }

            a[i] = (int)left;
            b[i] = (int)right;
            if (a[i] != left || b[i] != right)
            {
                return false;
            }
        }

        return true;
    }

    private void CopyToInterleaved(Span<float> destination, int start, int count)
    {
        int channels = _frameChannels;
        float scale = _scales[StreamInfo.BitsPerSample];
        for (int c = 0; c < channels; c++)
        {
            ReadOnlySpan<int> src = _channelBuffers[c].AsSpan(start, count);
            int d = c;
            for (int i = 0; i < src.Length; i++, d += channels)
            {
                destination[d] = src[i] * scale;
            }
        }
    }

    private (long Offset, long Sample) BisectForSample(long target)
    {
        long lo = _firstFrameOffset;
        long hi = _streamLength;
        long bestOffset = _firstFrameOffset;
        long bestSample = 0;
        for (int iter = 0; iter < 24 && hi - lo > 4096; iter++)
        {
            long mid = lo + ((hi - lo) / 2);
            SeekStreamTo(mid);
            _frameBlockSize = 0;
            FrameStatus status = DecodeNextFrame();
            if (status == FrameStatus.Fatal)
            {
                break; // zona dañada: no repetir el trabajo en cada paso de la bisección
            }

            if (status != FrameStatus.Ok)
            {
                hi = mid;
                continue;
            }

            long frameStart = _frameFirstSample;
            long frameOffset = _lastFrameOffset;
            if (frameStart <= target)
            {
                bestOffset = frameOffset;
                bestSample = frameStart;
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return (bestOffset, bestSample);
    }

    private void SeekStreamTo(long offset)
    {
        _stream!.Position = Math.Clamp(offset, 0, _streamLength);
        _inputStart = 0;
        _inputEnd = 0;
        _inputStreamPos = _stream.Position;
        _streamEof = false;
        _frameReadIndex = 0;
        _frameBlockSize = 0;
    }

    /// <summary>Garantiza al menos <paramref name="minBytes"/> disponibles desde <see cref="_inputStart"/> (si el stream los tiene).</summary>
    private void EnsureInput(int minBytes)
    {
        int available = _inputEnd - _inputStart;
        if (available >= minBytes || _streamEof)
        {
            return;
        }

        if (_inputStart > 0)
        {
            Buffer.BlockCopy(_input, _inputStart, _input, 0, available);
            _inputStart = 0;
            _inputEnd = available;
        }

        while (_inputEnd < _input.Length)
        {
            int read = _stream!.Read(_input, _inputEnd, _input.Length - _inputEnd);
            if (read <= 0)
            {
                _streamEof = true;
                break;
            }

            _inputEnd += read;
            _inputStreamPos += read;
        }
    }

    private Result Fail(ErrorCode code, string? detail)
    {
        LastError = code;
        return Result.Fail(code, detail);
    }
}
