using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>
/// MP3: ID3v2 (inicio), ID3v1 (final, como respaldo) y duración exacta a partir de la cabecera
/// Xing/Info o VBRI; si no existen, estimación CBR por tamaño.
/// </summary>
internal static class Mp3MetadataParser
{
    private const int SyncScanLength = 128 * 1024;
    private const int Id3v1Length = 128;

    private static ReadOnlySpan<short> BitratesV1L3 => [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];

    private static ReadOnlySpan<short> BitratesV2L3 => [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];

    private static ReadOnlySpan<int> SampleRatesV1 => [44100, 48000, 32000, 0];

    public static bool Read(Stream stream, TagAccumulator tags, out AudioProperties audio)
    {
        audio = AudioProperties.Unknown;
        long audioStart = 0;

        // Puede haber varios tags ID3v2 consecutivos (ficheros re-etiquetados).
        for (int i = 0; i < 4; i++)
        {
            long length = Id3v2Parser.Read(stream, tags, readPictures: false);
            if (length == 0)
            {
                break;
            }

            audioStart = stream.Position;
        }

        long fileLength = stream.Length;
        long audioEnd = fileLength;
        if (HasId3v1(stream, out bool _))
        {
            audioEnd -= Id3v1Length;
            if (tags.Title.Length == 0 && tags.Artist.Length == 0)
            {
                ReadId3v1(stream, tags);
            }
        }

        stream.Position = audioStart;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(SyncScanLength);
        try
        {
            int read = stream.ReadAtLeast(buffer.AsSpan(0, SyncScanLength), SyncScanLength, throwOnEndOfStream: false);
            ReadOnlySpan<byte> scan = buffer.AsSpan(0, read);
            int frameOffset = FindFirstFrame(scan);
            if (frameOffset < 0)
            {
                return false;
            }

            ReadOnlySpan<byte> frame = scan[frameOffset..];
            if (!TryParseHeader(frame, out FrameHeader header))
            {
                return false;
            }

            long firstFrame = audioStart + frameOffset;
            double seconds;
            int kbps;
            if (TryReadXing(frame, header, out long frames, out long bytes) || TryReadVbri(frame, out frames, out bytes))
            {
                seconds = frames * (double)header.SamplesPerFrame / header.SampleRate;
                long audioBytes = bytes > 0 ? bytes : audioEnd - firstFrame;
                kbps = seconds > 0.1 ? (int)(audioBytes * 8 / seconds / 1000) : header.BitrateKbps;
            }
            else
            {
                kbps = header.BitrateKbps;
                seconds = kbps > 0 ? (audioEnd - firstFrame) * 8.0 / (kbps * 1000.0) : 0;
            }

            audio = new AudioProperties(AudioFormat.Mp3, seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero, header.SampleRate, header.Channels, 0, kbps);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int FindFirstFrame(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i + 4 <= data.Length; i++)
        {
            if (data[i] != 0xFF || (data[i + 1] & 0xE0) != 0xE0)
            {
                continue;
            }

            if (!TryParseHeader(data[i..], out FrameHeader header))
            {
                continue;
            }

            // Confirmación: el siguiente frame también debe ser válido (evita falsos positivos).
            int next = i + header.FrameLength;
            if (next + 4 > data.Length || TryParseHeader(data[next..], out _))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out FrameHeader header)
    {
        header = default;
        if (data.Length < 4 || data[0] != 0xFF || (data[1] & 0xE0) != 0xE0)
        {
            return false;
        }

        int versionBits = (data[1] >> 3) & 0x03; // 0 = 2.5, 2 = 2, 3 = 1
        int layerBits = (data[1] >> 1) & 0x03;   // 1 = Layer III
        int bitrateIndex = data[2] >> 4;
        int rateIndex = (data[2] >> 2) & 0x03;
        if (versionBits == 1 || layerBits != 1 || bitrateIndex is 0 or 15 || rateIndex == 3)
        {
            return false;
        }

        bool mpeg1 = versionBits == 3;
        int sampleRate = SampleRatesV1[rateIndex] >> (versionBits == 3 ? 0 : versionBits == 2 ? 1 : 2);
        int bitrate = mpeg1 ? BitratesV1L3[bitrateIndex] : BitratesV2L3[bitrateIndex];
        int padding = (data[2] >> 1) & 0x01;
        int channelMode = data[3] >> 6;
        int samplesPerFrame = mpeg1 ? 1152 : 576;
        int frameLength = (samplesPerFrame / 8 * bitrate * 1000 / sampleRate) + padding;
        if (frameLength < 24)
        {
            return false;
        }

        header = new FrameHeader(mpeg1, sampleRate, bitrate, channelMode == 3 ? 1 : 2, samplesPerFrame, frameLength);
        return true;
    }

    private static bool TryReadXing(ReadOnlySpan<byte> frame, in FrameHeader header, out long frames, out long bytes)
    {
        frames = 0;
        bytes = 0;
        int offset = header.IsMpeg1 ? (header.Channels == 1 ? 21 : 36) : (header.Channels == 1 ? 13 : 21);
        if (frame.Length < offset + 16)
        {
            return false;
        }

        ReadOnlySpan<byte> tag = frame.Slice(offset, 4);
        if (!tag.SequenceEqual("Xing"u8) && !tag.SequenceEqual("Info"u8))
        {
            return false;
        }

        uint flags = BinaryPrimitives.ReadUInt32BigEndian(frame[(offset + 4)..]);
        int pos = offset + 8;
        if ((flags & 0x01) != 0)
        {
            frames = BinaryPrimitives.ReadUInt32BigEndian(frame[pos..]);
            pos += 4;
        }

        if ((flags & 0x02) != 0 && frame.Length >= pos + 4)
        {
            bytes = BinaryPrimitives.ReadUInt32BigEndian(frame[pos..]);
        }

        return frames > 0;
    }

    private static bool TryReadVbri(ReadOnlySpan<byte> frame, out long frames, out long bytes)
    {
        frames = 0;
        bytes = 0;
        const int offset = 36;
        if (frame.Length < offset + 18 || !frame.Slice(offset, 4).SequenceEqual("VBRI"u8))
        {
            return false;
        }

        bytes = BinaryPrimitives.ReadUInt32BigEndian(frame[(offset + 10)..]);
        frames = BinaryPrimitives.ReadUInt32BigEndian(frame[(offset + 14)..]);
        return frames > 0;
    }

    private static bool HasId3v1(Stream stream, out bool hasTrack)
    {
        hasTrack = false;
        if (stream.Length < Id3v1Length)
        {
            return false;
        }

        Span<byte> tag = stackalloc byte[3];
        stream.Position = stream.Length - Id3v1Length;
        return MetadataStream.ReadExactly(stream, tag) && tag.SequenceEqual("TAG"u8);
    }

    private static void ReadId3v1(Stream stream, TagAccumulator tags)
    {
        Span<byte> tag = stackalloc byte[Id3v1Length];
        stream.Position = stream.Length - Id3v1Length;
        if (!MetadataStream.ReadExactly(stream, tag))
        {
            return;
        }

        tags.Set("TITLE", Field(tag.Slice(3, 30)));
        tags.Set("ARTIST", Field(tag.Slice(33, 30)));
        tags.Set("ALBUM", Field(tag.Slice(63, 30)));
        tags.Set("DATE", Field(tag.Slice(93, 4)));
        if (tag[125] == 0 && tag[126] != 0)
        {
            tags.TrackNumber = tag[126];
            tags.Set("COMMENT", Field(tag.Slice(97, 28)));
        }
        else
        {
            tags.Set("COMMENT", Field(tag.Slice(97, 30)));
        }

        if (tag[127] != 255)
        {
            tags.Set("GENRE", tag[127].ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static string Field(ReadOnlySpan<byte> raw)
    {
        int nul = raw.IndexOf((byte)0);
        if (nul >= 0)
        {
            raw = raw[..nul];
        }

        return Encoding.Latin1.GetString(raw).Trim();
    }

    private readonly record struct FrameHeader(bool IsMpeg1, int SampleRate, int BitrateKbps, int Channels, int SamplesPerFrame, int FrameLength);
}
