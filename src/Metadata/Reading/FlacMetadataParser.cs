using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>Lectura de bloques de metadatos FLAC: STREAMINFO, VORBIS_COMMENT y PICTURE.</summary>
internal static class FlacMetadataParser
{
    private const int BlockStreamInfo = 0;
    private const int BlockVorbisComment = 4;
    private const int BlockPicture = 6;
    private const int MaxBlocks = 1024;

    /// <summary>Lee propiedades + tags. El stream debe estar posicionado en "fLaC".</summary>
    public static bool Read(Stream stream, TagAccumulator tags, out AudioProperties audio)
    {
        audio = AudioProperties.Unknown;
        Span<byte> header = stackalloc byte[4];
        if (!MetadataStream.ReadExactly(stream, header) || !header.SequenceEqual("fLaC"u8))
        {
            return false;
        }

        long audioStart = 0;
        bool haveInfo = false;
        Span<byte> info = stackalloc byte[34];
        for (int i = 0; i < MaxBlocks; i++)
        {
            if (!MetadataStream.ReadExactly(stream, header))
            {
                break;
            }

            bool last = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            long blockStart = stream.Position;
            if (type == BlockStreamInfo && length >= 34)
            {
                if (!MetadataStream.ReadExactly(stream, info))
                {
                    return false;
                }

                haveInfo = true;
            }
            else if (type == BlockVorbisComment && length <= MetadataStream.MaxTextPayload)
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(length, 1));
                try
                {
                    if (MetadataStream.ReadExactly(stream, buffer.AsSpan(0, length)))
                    {
                        VorbisCommentParser.Parse(buffer.AsSpan(0, length), tags);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            else if (type == BlockPicture)
            {
                tags.HasArtwork = true;
            }

            stream.Position = blockStart;
            if (!MetadataStream.Skip(stream, length))
            {
                break;
            }

            if (last)
            {
                audioStart = stream.Position;
                break;
            }
        }

        if (!haveInfo)
        {
            return false;
        }

        int sampleRate = (info[10] << 12) | (info[11] << 4) | (info[12] >> 4);
        int channels = ((info[12] >> 1) & 0x07) + 1;
        int bits = (((info[12] & 0x01) << 4) | (info[13] >> 4)) + 1;
        long totalSamples = ((long)(info[13] & 0x0F) << 32) | BinaryPrimitives.ReadUInt32BigEndian(info[14..]);
        TimeSpan duration = sampleRate > 0 && totalSamples > 0 ? TagAccumulator.ToDuration((double)totalSamples / sampleRate) : TimeSpan.Zero;
        int kbps = 0;
        if (duration.TotalSeconds > 0.5 && audioStart > 0)
        {
            kbps = (int)((stream.Length - audioStart) * 8 / duration.TotalSeconds / 1000);
        }

        audio = new AudioProperties(AudioFormat.Flac, duration, sampleRate, channels, bits, kbps);
        return sampleRate > 0;
    }

    /// <summary>Busca el primer bloque PICTURE (preferencia: portada frontal, tipo 3).</summary>
    public static PictureLocation FindPicture(Stream stream)
    {
        Span<byte> header = stackalloc byte[4];
        if (!MetadataStream.ReadExactly(stream, header) || !header.SequenceEqual("fLaC"u8))
        {
            return default;
        }

        PictureLocation best = default;
        Span<byte> picHeader = stackalloc byte[8];
        for (int i = 0; i < MaxBlocks; i++)
        {
            if (!MetadataStream.ReadExactly(stream, header))
            {
                break;
            }

            bool last = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            long blockStart = stream.Position;
            if (type == BlockPicture)
            {
                PictureLocation found = ParsePictureHeader(stream, blockStart + length);
                if (found.IsValid && (!best.IsValid || (found.PictureType == 3 && best.PictureType != 3)))
                {
                    best = found;
                }
            }

            stream.Position = blockStart;
            if (last || !MetadataStream.Skip(stream, length))
            {
                break;
            }
        }

        return best;
    }

    /// <summary>
    /// Estructura PICTURE (FLAC y METADATA_BLOCK_PICTURE): tipo, MIME, descripción, dimensiones y datos.
    /// </summary>
    internal static PictureLocation ParsePictureHeader(Stream stream, long blockEnd)
    {
        Span<byte> u32 = stackalloc byte[4];
        if (!MetadataStream.ReadExactly(stream, u32))
        {
            return default;
        }

        int pictureType = (int)BinaryPrimitives.ReadUInt32BigEndian(u32);
        if (!MetadataStream.ReadExactly(stream, u32))
        {
            return default;
        }

        uint mimeLength = BinaryPrimitives.ReadUInt32BigEndian(u32);
        if (mimeLength > 256)
        {
            return default;
        }

        Span<byte> mime = stackalloc byte[(int)mimeLength];
        if (!MetadataStream.ReadExactly(stream, mime) || !MetadataStream.ReadExactly(stream, u32))
        {
            return default;
        }

        uint descLength = BinaryPrimitives.ReadUInt32BigEndian(u32);
        if (!MetadataStream.Skip(stream, descLength))
        {
            return default;
        }

        Span<byte> dims = stackalloc byte[20];
        if (!MetadataStream.ReadExactly(stream, dims))
        {
            return default;
        }

        int width = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(dims), int.MaxValue);
        int height = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(dims[4..]), int.MaxValue);
        uint dataLength = BinaryPrimitives.ReadUInt32BigEndian(dims[16..]);
        long dataOffset = stream.Position;
        if (dataLength == 0 || dataLength > MetadataStream.MaxPicturePayload || dataOffset + dataLength > blockEnd)
        {
            return default;
        }

        return new PictureLocation(dataOffset, (int)dataLength, pictureType, ImageProbe.MimeFromName(mime), width, height);
    }
}

/// <summary>Posición de una carátula embebida dentro del fichero.</summary>
internal readonly record struct PictureLocation(long Offset, int Length, int PictureType, ArtworkMimeType Mime, int Width, int Height)
{
    public bool IsValid => Length > 0;
}
