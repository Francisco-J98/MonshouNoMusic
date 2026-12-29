using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Unicode;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>RIFF/WAVE: chunk <c>fmt </c>, tamaño de <c>data</c>, <c>LIST/INFO</c> y chunk <c>id3 </c>.</summary>
internal static class WavMetadataParser
{
    /// <summary>Tope de chunks que se recorren. El escritor no genera ficheros con más: siempre se puede releer lo escrito.</summary>
    public const int MaxChunks = 4096;

    public static bool Read(Stream stream, TagAccumulator tags, out AudioProperties audio)
    {
        audio = AudioProperties.Unknown;
        Span<byte> riff = stackalloc byte[12];
        if (!MetadataStream.ReadExactly(stream, riff) || !riff[..4].SequenceEqual("RIFF"u8) || !riff[8..].SequenceEqual("WAVE"u8))
        {
            return false;
        }

        int channels = 0;
        int sampleRate = 0;
        int bits = 0;
        int byteRate = 0;
        long dataSize = -1;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> fmt = stackalloc byte[16];
        for (int i = 0; i < MaxChunks && MetadataStream.ReadExactly(stream, chunk); i++)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long start = stream.Position;
            ReadOnlySpan<byte> id = chunk[..4];
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                if (!MetadataStream.ReadExactly(stream, fmt))
                {
                    return false;
                }

                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                sampleRate = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..]), int.MaxValue);
                byteRate = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(fmt[8..]), int.MaxValue);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                // Ficheros en streaming pueden declarar 0 o 0xFFFFFFFF: se usa el tamaño real restante.
                long remaining = stream.Length - start;
                dataSize = size == 0 || size == uint.MaxValue || size > remaining ? remaining : size;
            }
            else if (id.SequenceEqual("LIST"u8) && size >= 4 && size <= MetadataStream.MaxTextPayload)
            {
                ReadList(stream, (int)size, tags);
            }
            else if ((id.SequenceEqual("id3 "u8) || id.SequenceEqual("ID3 "u8)) && size > 10)
            {
                Id3v2Parser.Read(stream, tags, readPictures: false);
            }

            stream.Position = start;
            long next = (long)size + (size & 1);
            if (!MetadataStream.Skip(stream, next))
            {
                break;
            }
        }

        if (sampleRate <= 0 || channels <= 0)
        {
            return false;
        }

        TimeSpan duration = byteRate > 0 && dataSize > 0 ? TagAccumulator.ToDuration((double)dataSize / byteRate) : TimeSpan.Zero;
        audio = new AudioProperties(AudioFormat.Wav, duration, sampleRate, channels, bits, (int)(byteRate * 8L / 1000));
        return true;
    }

    private static void ReadList(Stream stream, int size, TagAccumulator tags)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            Span<byte> data = buffer.AsSpan(0, size);
            if (!MetadataStream.ReadExactly(stream, data) || !data[..4].SequenceEqual("INFO"u8))
            {
                return;
            }

            int pos = 4;
            while (pos + 8 <= size)
            {
                ReadOnlySpan<byte> id = data.Slice(pos, 4);
                int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]), int.MaxValue);
                pos += 8;
                if (length > size - pos)
                {
                    return;
                }

                ReadOnlySpan<byte> raw = data.Slice(pos, length);
                int nul = raw.IndexOf((byte)0);
                if (nul >= 0)
                {
                    raw = raw[..nul];
                }

                string? key = MapInfoKey(id);
                if (key is not null && raw.Length > 0)
                {
                    tags.Set(key, DecodeInfo(raw));
                }

                pos += length + (length & 1);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>INFO suele ser UTF-8 en software moderno; si no es válido, Latin-1.</summary>
    private static string DecodeInfo(ReadOnlySpan<byte> raw) =>
        Utf8.IsValid(raw) ? Encoding.UTF8.GetString(raw) : Encoding.Latin1.GetString(raw);

    private static string? MapInfoKey(ReadOnlySpan<byte> id)
    {
        if (id.SequenceEqual("INAM"u8)) { return "TITLE"; }
        if (id.SequenceEqual("IART"u8)) { return "ARTIST"; }
        if (id.SequenceEqual("IPRD"u8)) { return "ALBUM"; }
        if (id.SequenceEqual("IGNR"u8)) { return "GENRE"; }
        if (id.SequenceEqual("ICRD"u8)) { return "DATE"; }
        if (id.SequenceEqual("ICMT"u8)) { return "COMMENT"; }
        if (id.SequenceEqual("ITRK"u8) || id.SequenceEqual("IPRT"u8)) { return "TRACKNUMBER"; }
        if (id.SequenceEqual("IMUS"u8)) { return "COMPOSER"; }
        return null;
    }
}
