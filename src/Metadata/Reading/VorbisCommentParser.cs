using System;
using System.Buffers.Binary;
using System.Text;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>Parser de Vorbis Comments (FLAC bloque 4 y paquete de comentarios Ogg). Tolerante a truncado.</summary>
internal static class VorbisCommentParser
{
    private const int MaxComments = 4096;

    public static void Parse(ReadOnlySpan<byte> data, TagAccumulator tags)
    {
        if (data.Length < 8)
        {
            return;
        }

        int pos = 0;
        uint vendorLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
        pos += 4;
        if (vendorLength > data.Length - pos)
        {
            return;
        }

        pos += (int)vendorLength;
        if (pos + 4 > data.Length)
        {
            return;
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        for (uint i = 0; i < count && i < MaxComments; i++)
        {
            if (pos + 4 > data.Length)
            {
                return;
            }

            uint len = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            if (len > data.Length - pos)
            {
                return;
            }

            ReadOnlySpan<byte> entry = data.Slice(pos, (int)len);
            pos += (int)len;
            int eq = entry.IndexOf((byte)'=');
            if (eq is <= 0 or > 64)
            {
                continue;
            }

            string key = Encoding.ASCII.GetString(entry[..eq]);
            if (key.Equals("METADATA_BLOCK_PICTURE", StringComparison.OrdinalIgnoreCase))
            {
                tags.HasArtwork = true;
                continue;
            }

            if (entry.Length > MetadataStream.MaxTextPayload)
            {
                continue;
            }

            tags.Set(key, Encoding.UTF8.GetString(entry[(eq + 1)..]));
        }
    }
}
