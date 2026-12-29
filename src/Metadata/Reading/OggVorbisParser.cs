using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>
/// Lectura de Ogg Vorbis: cabecera de identificación, paquete de comentarios (reensamblado entre
/// páginas) y duración a partir de la última granule position.
/// </summary>
internal static class OggVorbisParser
{
    private const int PageHeaderLength = 27;
    private const int MaxCommentPacket = 16 << 20;
    private const int TailScanLength = 64 * 1024;
    private const int MaxPages = 4096;

    public static bool Read(Stream stream, TagAccumulator tags, out AudioProperties audio)
    {
        audio = AudioProperties.Unknown;
        using var packets = new OggPacketReader(stream, MaxCommentPacket);
        if (!packets.TryReadPacket(out ReadOnlySpan<byte> ident) || ident.Length < 30 || ident[0] != 1 || !ident.Slice(1, 6).SequenceEqual("vorbis"u8))
        {
            return false;
        }

        int channels = ident[11];
        int sampleRate = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(ident[12..]), int.MaxValue);
        int nominalBitrate = BinaryPrimitives.ReadInt32LittleEndian(ident[20..]);
        uint serial = packets.Serial;

        if (packets.TryReadPacket(out ReadOnlySpan<byte> comment) && comment.Length > 7 && comment[0] == 3 && comment.Slice(1, 6).SequenceEqual("vorbis"u8))
        {
            VorbisCommentParser.Parse(comment[7..], tags);
        }

        long granule = FindLastGranule(stream, serial);
        TimeSpan duration = sampleRate > 0 && granule > 0 ? TagAccumulator.ToDuration((double)granule / sampleRate) : TimeSpan.Zero;
        int kbps = nominalBitrate > 0 ? nominalBitrate / 1000 : 0;
        if (kbps == 0 && duration.TotalSeconds > 0.5)
        {
            kbps = (int)(stream.Length * 8 / duration.TotalSeconds / 1000);
        }

        audio = new AudioProperties(AudioFormat.OggVorbis, duration, sampleRate, channels, 0, kbps);
        return sampleRate > 0 && channels > 0;
    }

    /// <summary>Devuelve una copia (alquilada) del paquete de comentarios para extraer METADATA_BLOCK_PICTURE.</summary>
    public static byte[]? ReadCommentPacket(Stream stream, out int length)
    {
        length = 0;
        using var packets = new OggPacketReader(stream, MaxCommentPacket);
        if (!packets.TryReadPacket(out _) || !packets.TryReadPacket(out ReadOnlySpan<byte> comment) || comment.Length <= 7 || comment[0] != 3)
        {
            return null;
        }

        byte[] copy = ArrayPool<byte>.Shared.Rent(comment.Length - 7);
        comment[7..].CopyTo(copy);
        length = comment.Length - 7;
        return copy;
    }

    private static long FindLastGranule(Stream stream, uint serial)
    {
        long length = stream.Length;
        int scan = (int)Math.Min(TailScanLength, length);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(scan);
        try
        {
            stream.Position = length - scan;
            if (!MetadataStream.ReadExactly(stream, buffer.AsSpan(0, scan)))
            {
                return 0;
            }

            ReadOnlySpan<byte> tail = buffer.AsSpan(0, scan);
            for (int i = scan - PageHeaderLength; i >= 0; i--)
            {
                if (tail[i] != (byte)'O' || !tail.Slice(i, 4).SequenceEqual("OggS"u8))
                {
                    continue;
                }

                long granule = BinaryPrimitives.ReadInt64LittleEndian(tail[(i + 6)..]);
                uint pageSerial = BinaryPrimitives.ReadUInt32LittleEndian(tail[(i + 14)..]);
                if (granule > 0 && pageSerial == serial)
                {
                    return granule;
                }
            }

            return 0;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reensamblador mínimo de paquetes Ogg del primer flujo lógico.</summary>
    private sealed class OggPacketReader : IDisposable
    {
        private readonly Stream _stream;
        private readonly int _maxPacket;
        private readonly byte[] _segments = new byte[255];
        private byte[] _packet;
        private int _packetLength;
        private int _segmentCount;
        private int _segmentIndex;
        private bool _haveSerial;
        private int _pages;

        public OggPacketReader(Stream stream, int maxPacket)
        {
            _stream = stream;
            _maxPacket = maxPacket;
            _packet = ArrayPool<byte>.Shared.Rent(4096);
        }

        public uint Serial { get; private set; }

        public bool TryReadPacket(out ReadOnlySpan<byte> packet)
        {
            packet = default;
            _packetLength = 0;
            while (true)
            {
                if (_segmentIndex >= _segmentCount && !NextPage())
                {
                    return false;
                }

                while (_segmentIndex < _segmentCount)
                {
                    int lacing = _segments[_segmentIndex++];
                    if (!Append(lacing))
                    {
                        return false;
                    }

                    if (lacing < 255)
                    {
                        packet = _packet.AsSpan(0, _packetLength);
                        return true;
                    }
                }
            }
        }

        private bool Append(int count)
        {
            if (count == 0)
            {
                return true;
            }

            if (_packetLength + count > _maxPacket)
            {
                return false;
            }

            if (_packetLength + count > _packet.Length)
            {
                byte[] bigger = ArrayPool<byte>.Shared.Rent(Math.Max(_packet.Length * 2, _packetLength + count));
                _packet.AsSpan(0, _packetLength).CopyTo(bigger);
                ArrayPool<byte>.Shared.Return(_packet);
                _packet = bigger;
            }

            if (!MetadataStream.ReadExactly(_stream, _packet.AsSpan(_packetLength, count)))
            {
                return false;
            }

            _packetLength += count;
            return true;
        }

        private bool NextPage()
        {
            Span<byte> header = stackalloc byte[PageHeaderLength];
            while (_pages++ < MaxPages)
            {
                if (!MetadataStream.ReadExactly(_stream, header) || !header[..4].SequenceEqual("OggS"u8))
                {
                    return false;
                }

                uint serial = BinaryPrimitives.ReadUInt32LittleEndian(header[14..]);
                int count = header[26];
                if (!MetadataStream.ReadExactly(_stream, _segments.AsSpan(0, count)))
                {
                    return false;
                }

                if (!_haveSerial)
                {
                    Serial = serial;
                    _haveSerial = true;
                }

                if (serial != Serial)
                {
                    // Página de otro flujo lógico (multiplexado): se salta entera.
                    int skip = 0;
                    for (int i = 0; i < count; i++)
                    {
                        skip += _segments[i];
                    }

                    if (!MetadataStream.Skip(_stream, skip))
                    {
                        return false;
                    }

                    continue;
                }

                _segmentCount = count;
                _segmentIndex = 0;
                return true;
            }

            return false;
        }

        public void Dispose() => ArrayPool<byte>.Shared.Return(_packet);
    }
}
