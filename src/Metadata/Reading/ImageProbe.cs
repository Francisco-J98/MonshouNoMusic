using System;
using System.Buffers.Binary;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>Identifica tipo y dimensiones de imagen por sus bytes mágicos (PNG, JPEG, WebP, BMP).</summary>
public static class ImageProbe
{
    /// <summary>Lado máximo de una imagen que se acepta descomprimir.</summary>
    public const int MaxDimension = 8192;

    /// <summary>Píxeles máximos (~160 MB en RGBA): un PNG de 1 MB puede declarar 268 millones.</summary>
    public const long MaxPixels = 40_000_000;

    /// <summary>Las dimensiones declaradas permiten descomprimir la imagen sin agotar la memoria.</summary>
    public static bool IsSafeToDecode(int width, int height) =>
        width is > 0 and <= MaxDimension && height is > 0 and <= MaxDimension && (long)width * height <= MaxPixels;

    public static ArtworkMimeType MimeFromName(ReadOnlySpan<byte> mime)
    {
        if (mime.IndexOf("png"u8) >= 0 || mime.IndexOf("PNG"u8) >= 0)
        {
            return ArtworkMimeType.Png;
        }

        if (mime.IndexOf("jp"u8) >= 0 || mime.IndexOf("JP"u8) >= 0)
        {
            return ArtworkMimeType.Jpeg;
        }

        if (mime.IndexOf("webp"u8) >= 0)
        {
            return ArtworkMimeType.WebP;
        }

        return mime.IndexOf("bmp"u8) >= 0 ? ArtworkMimeType.Bmp : ArtworkMimeType.Unknown;
    }

    /// <summary>Detecta el formato real; devuelve <see cref="ArtworkMimeType.Unknown"/> si no es una imagen soportada.</summary>
    public static ArtworkMimeType Detect(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length >= 24 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            width = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), int.MaxValue);
            height = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[20..]), int.MaxValue);
            return ArtworkMimeType.Png;
        }

        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            ProbeJpeg(data, out width, out height);
            return ArtworkMimeType.Jpeg;
        }

        if (data.Length >= 30 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            ProbeWebP(data, out width, out height);
            return ArtworkMimeType.WebP;
        }

        if (data.Length >= 26 && data[0] == (byte)'B' && data[1] == (byte)'M')
        {
            width = (int)Math.Min(Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[18..])), int.MaxValue);
            height = (int)Math.Min(Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[22..])), int.MaxValue);
            return ArtworkMimeType.Bmp;
        }

        return ArtworkMimeType.Unknown;
    }

    private static void ProbeJpeg(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        int pos = 2;
        while (pos + 9 < data.Length)
        {
            if (data[pos] != 0xFF)
            {
                pos++;
                continue;
            }

            byte marker = data[pos + 1];
            if (marker == 0xFF)
            {
                pos++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                pos += 2;
                continue;
            }

            int segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 2)..]);
            bool isSof = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
            if (isSof)
            {
                height = BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 5)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(pos + 7)..]);
                return;
            }

            if (segmentLength < 2)
            {
                return;
            }

            pos += 2 + segmentLength;
        }
    }

    private static void ProbeWebP(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        ReadOnlySpan<byte> chunk = data.Slice(12, 4);
        if (chunk.SequenceEqual("VP8X"u8))
        {
            width = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
            height = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
        }
        else if (chunk.SequenceEqual("VP8 "u8) && data.Length >= 30)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF;
            height = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF;
        }
        else if (chunk.SequenceEqual("VP8L"u8) && data.Length >= 25)
        {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            width = (int)(bits & 0x3FFF) + 1;
            height = (int)((bits >> 14) & 0x3FFF) + 1;
        }
    }
}
