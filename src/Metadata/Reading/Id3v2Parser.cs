using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>
/// Lector ID3v2.2/2.3/2.4 en streaming: solo carga los frames de texto que interesan y salta
/// las imágenes (APIC/PIC) con <c>Seek</c>, por lo que el coste no depende del tamaño de la carátula.
/// Soporta unsynchronisation (global v2.3 y por frame v2.4), data-length indicator y frames
/// comprimidos/cifrados (se ignoran).
/// </summary>
internal static class Id3v2Parser
{
    private const int HeaderLength = 10;
    private const int MaxFrames = 2048;

    /// <summary>
    /// Lee el tag en la posición actual. Devuelve la longitud total del tag (0 si no hay).
    /// El stream queda posicionado al final del tag.
    /// </summary>
    public static long Read(Stream stream, TagAccumulator tags, bool readPictures)
    {
        long start = stream.Position;
        if (!TryReadHeader(stream, out int version, out byte flags, out int tagSize))
        {
            stream.Position = start;
            return 0;
        }

        bool footer = version == 4 && (flags & 0x10) != 0;
        long total = HeaderLength + (long)tagSize + (footer ? HeaderLength : 0);
        long end = Math.Min(start + HeaderLength + tagSize, stream.Length);
        bool globalUnsync = (flags & 0x80) != 0 && version < 4;
        if (globalUnsync)
        {
            ReadUnsynchronisedTag(stream, version, flags, tagSize, tags);
        }
        else
        {
            ReadFrames(stream, version, flags, end, tags, null);
        }

        stream.Position = Math.Min(start + total, stream.Length);
        return total;
    }

    /// <summary>Localiza la mejor carátula APIC/PIC (portada frontal preferida).</summary>
    public static PictureLocation FindPicture(Stream stream)
    {
        long start = stream.Position;
        if (!TryReadHeader(stream, out int version, out byte flags, out int tagSize) || ((flags & 0x80) != 0 && version < 4))
        {
            // Las carátulas bajo unsynchronisation global (muy raras) no se extraen en streaming.
            stream.Position = start;
            return default;
        }

        var finder = new PictureFinder();
        ReadFrames(stream, version, flags, Math.Min(start + HeaderLength + tagSize, stream.Length), null, finder);
        return finder.Best;
    }

    private static bool TryReadHeader(Stream stream, out int version, out byte flags, out int tagSize)
    {
        Span<byte> header = stackalloc byte[HeaderLength];
        version = 0;
        flags = 0;
        tagSize = 0;
        if (!MetadataStream.ReadExactly(stream, header) || !header[..3].SequenceEqual("ID3"u8))
        {
            return false;
        }

        version = header[3];
        flags = header[5];
        if (version is < 2 or > 4 || !TryReadSyncSafe(header[6..], out tagSize))
        {
            return false;
        }

        return true;
    }

    private static void ReadUnsynchronisedTag(Stream stream, int version, byte flags, int tagSize, TagAccumulator tags)
    {
        int available = (int)Math.Min(tagSize, stream.Length - stream.Position);
        if (available <= 0 || available > 64 << 20)
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(available);
        try
        {
            if (!MetadataStream.ReadExactly(stream, buffer.AsSpan(0, available)))
            {
                return;
            }

            int length = RemoveUnsynchronisation(buffer.AsSpan(0, available));
            using var memory = new MemoryStream(buffer, 0, length, writable: false);
            ReadFrames(memory, version, (byte)(flags & 0x7F), length, tags, null);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ReadFrames(Stream stream, int version, byte flags, long end, TagAccumulator? tags, PictureFinder? pictures)
    {
        if ((flags & 0x40) != 0 && !SkipExtendedHeader(stream, version))
        {
            return;
        }

        int headerLength = version == 2 ? 6 : 10;
        Span<byte> frameHeader = stackalloc byte[10];
        Span<byte> idBuffer = stackalloc byte[4];
        for (int i = 0; i < MaxFrames; i++)
        {
            if (stream.Position + headerLength > end || !MetadataStream.ReadExactly(stream, frameHeader[..headerLength]))
            {
                return;
            }

            if (frameHeader[0] == 0)
            {
                return; // padding
            }

            int size;
            byte formatFlags = 0;
            if (version == 2)
            {
                size = (frameHeader[3] << 16) | (frameHeader[4] << 8) | frameHeader[5];
                if (!MapV22Id(frameHeader[..3], idBuffer))
                {
                    if (!MetadataStream.Skip(stream, size))
                    {
                        return;
                    }

                    continue;
                }
            }
            else
            {
                frameHeader[..4].CopyTo(idBuffer);
                if (version == 4)
                {
                    if (!TryReadSyncSafe(frameHeader[4..], out size))
                    {
                        // Algunos codificadores escriben tamaños v2.3 en tags v2.4.
                        size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(frameHeader[4..]), int.MaxValue);
                    }
                }
                else
                {
                    size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(frameHeader[4..]), int.MaxValue);
                }

                formatFlags = frameHeader[9];
            }

            long payloadStart = stream.Position;
            if (size <= 0 || payloadStart + size > end)
            {
                return;
            }

            ProcessFrame(stream, version, idBuffer, size, formatFlags, tags, pictures);
            stream.Position = payloadStart + size;
        }
    }

    private static void ProcessFrame(Stream stream, int version, ReadOnlySpan<byte> id, int size, byte formatFlags, TagAccumulator? tags, PictureFinder? pictures)
    {
        bool compressed = version == 3 ? (formatFlags & 0x80) != 0 : version == 4 && (formatFlags & 0x08) != 0;
        bool encrypted = version == 3 ? (formatFlags & 0x40) != 0 : version == 4 && (formatFlags & 0x04) != 0;
        if (compressed || encrypted)
        {
            return;
        }

        bool unsync = version == 4 && (formatFlags & 0x02) != 0;
        bool dataLengthIndicator = version == 4 && (formatFlags & 0x01) != 0;
        bool isPicture = id.SequenceEqual("APIC"u8);
        if (isPicture)
        {
            if (tags is not null)
            {
                tags.HasArtwork = true;
            }

            if (pictures is not null && !unsync)
            {
                pictures.Inspect(stream, size, dataLengthIndicator, version);
            }

            return;
        }

        if (tags is null || size > MetadataStream.MaxTextPayload || !IsWanted(id))
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            Span<byte> payload = buffer.AsSpan(0, size);
            if (!MetadataStream.ReadExactly(stream, payload))
            {
                return;
            }

            if (dataLengthIndicator)
            {
                if (payload.Length < 4)
                {
                    return;
                }

                payload = payload[4..];
            }

            if (unsync)
            {
                payload = payload[..RemoveUnsynchronisation(payload)];
            }

            ApplyFrame(id, payload, tags);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsWanted(ReadOnlySpan<byte> id) =>
        id[0] == (byte)'T' || id.SequenceEqual("COMM"u8) || id.SequenceEqual("USLT"u8);

    private static void ApplyFrame(ReadOnlySpan<byte> id, ReadOnlySpan<byte> payload, TagAccumulator tags)
    {
        if (payload.Length < 2)
        {
            return;
        }

        byte encoding = payload[0];
        ReadOnlySpan<byte> body = payload[1..];
        if (id.SequenceEqual("TXXX"u8))
        {
            int split = FindTerminator(body, encoding, out int terminatorLength);
            if (split < 0)
            {
                return;
            }

            string description = DecodeText(body[..split], encoding);
            string value = DecodeText(body[(split + terminatorLength)..], encoding);
            tags.Set(description, value);
            return;
        }

        if (id.SequenceEqual("COMM"u8) || id.SequenceEqual("USLT"u8))
        {
            if (body.Length < 4)
            {
                return;
            }

            ReadOnlySpan<byte> afterLanguage = body[3..];
            int split = FindTerminator(afterLanguage, encoding, out int terminatorLength);
            string description = split >= 0 ? DecodeText(afterLanguage[..split], encoding) : string.Empty;
            ReadOnlySpan<byte> text = split >= 0 ? afterLanguage[(split + terminatorLength)..] : afterLanguage;
            if (id[0] == (byte)'U')
            {
                tags.Set("LYRICS", DecodeText(text, encoding));
            }
            else if (description.Length == 0 || description.Equals("Comment", StringComparison.OrdinalIgnoreCase))
            {
                tags.Set("COMMENT", DecodeText(text, encoding));
            }

            return;
        }

        string? key = MapTextFrame(id);
        if (key is not null)
        {
            tags.Set(key, DecodeText(body, encoding));
        }
    }

    private static string? MapTextFrame(ReadOnlySpan<byte> id)
    {
        if (id.SequenceEqual("TIT2"u8)) { return "TITLE"; }
        if (id.SequenceEqual("TPE1"u8)) { return "ARTIST"; }
        if (id.SequenceEqual("TPE2"u8)) { return "ALBUMARTIST"; }
        if (id.SequenceEqual("TALB"u8)) { return "ALBUM"; }
        if (id.SequenceEqual("TCON"u8)) { return "GENRE"; }
        if (id.SequenceEqual("TCOM"u8)) { return "COMPOSER"; }
        if (id.SequenceEqual("TYER"u8) || id.SequenceEqual("TDRC"u8) || id.SequenceEqual("TDOR"u8) || id.SequenceEqual("TORY"u8)) { return "DATE"; }
        if (id.SequenceEqual("TRCK"u8)) { return "TRACKNUMBER"; }
        if (id.SequenceEqual("TPOS"u8)) { return "DISCNUMBER"; }
        return null;
    }

    private static bool MapV22Id(ReadOnlySpan<byte> id, Span<byte> destination)
    {
        ReadOnlySpan<byte> mapped =
            id.SequenceEqual("TT2"u8) ? "TIT2"u8 :
            id.SequenceEqual("TP1"u8) ? "TPE1"u8 :
            id.SequenceEqual("TP2"u8) ? "TPE2"u8 :
            id.SequenceEqual("TAL"u8) ? "TALB"u8 :
            id.SequenceEqual("TCO"u8) ? "TCON"u8 :
            id.SequenceEqual("TCM"u8) ? "TCOM"u8 :
            id.SequenceEqual("TYE"u8) ? "TYER"u8 :
            id.SequenceEqual("TRK"u8) ? "TRCK"u8 :
            id.SequenceEqual("TPA"u8) ? "TPOS"u8 :
            id.SequenceEqual("COM"u8) ? "COMM"u8 :
            id.SequenceEqual("ULT"u8) ? "USLT"u8 :
            id.SequenceEqual("TXX"u8) ? "TXXX"u8 :
            id.SequenceEqual("PIC"u8) ? "APIC"u8 :
            default;
        if (mapped.IsEmpty)
        {
            return false;
        }

        mapped.CopyTo(destination);
        return true;
    }

    /// <summary>Decodifica texto ID3 (0 Latin-1, 1 UTF-16 con BOM, 2 UTF-16BE, 3 UTF-8). Los separadores nulos (v2.4) pasan a "; ".</summary>
    internal static string DecodeText(ReadOnlySpan<byte> data, byte encoding)
    {
        string text = encoding switch
        {
            1 => DecodeUtf16WithBom(data),
            2 => Encoding.BigEndianUnicode.GetString(data[..(data.Length & ~1)]),
            3 => Encoding.UTF8.GetString(data),
            _ => Encoding.Latin1.GetString(data),
        };

        text = text.TrimEnd('\0');
        return text.Contains('\0', StringComparison.Ordinal) ? text.Replace("\0", "; ", StringComparison.Ordinal) : text;
    }

    private static string DecodeUtf16WithBom(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(data[2..][..((data.Length - 2) & ~1)]);
        }

        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
        {
            data = data[2..];
        }

        // Los valores múltiples v2.4 repiten BOM tras cada nulo: se eliminan.
        string text = Encoding.Unicode.GetString(data[..(data.Length & ~1)]);
        return text.Replace("\uFEFF", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Posición del terminador de cadena según la codificación (doble nulo alineado en UTF-16).</summary>
    internal static int FindTerminator(ReadOnlySpan<byte> data, byte encoding, out int terminatorLength)
    {
        if (encoding is 1 or 2)
        {
            terminatorLength = 2;
            for (int i = 0; i + 1 < data.Length; i += 2)
            {
                if (data[i] == 0 && data[i + 1] == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        terminatorLength = 1;
        return data.IndexOf((byte)0);
    }

    private static bool SkipExtendedHeader(Stream stream, int version)
    {
        Span<byte> size = stackalloc byte[4];
        if (!MetadataStream.ReadExactly(stream, size))
        {
            return false;
        }

        if (version == 4)
        {
            // v2.4: tamaño syncsafe que incluye los 4 bytes de tamaño.
            return TryReadSyncSafe(size, out int extended) && extended >= 6 && MetadataStream.Skip(stream, extended - 4);
        }

        // v2.3: tamaño big-endian sin incluir los 4 bytes de tamaño.
        uint length = BinaryPrimitives.ReadUInt32BigEndian(size);
        return length <= 1024 && MetadataStream.Skip(stream, length);
    }

    internal static bool TryReadSyncSafe(ReadOnlySpan<byte> data, out int value)
    {
        value = 0;
        if (((data[0] | data[1] | data[2] | data[3]) & 0x80) != 0)
        {
            return false;
        }

        value = (data[0] << 21) | (data[1] << 14) | (data[2] << 7) | data[3];
        return true;
    }

    /// <summary>Elimina los bytes 0x00 insertados tras 0xFF. Devuelve la nueva longitud (in-place).</summary>
    internal static int RemoveUnsynchronisation(Span<byte> data)
    {
        int write = 0;
        for (int read = 0; read < data.Length; read++)
        {
            byte b = data[read];
            data[write++] = b;
            if (b == 0xFF && read + 1 < data.Length && data[read + 1] == 0x00)
            {
                read++;
            }
        }

        return write;
    }

    /// <summary>Lee la cabecera de un APIC sin cargar la imagen y guarda su posición.</summary>
    private sealed class PictureFinder
    {
        public PictureLocation Best;

        public void Inspect(Stream stream, int size, bool dataLengthIndicator, int version)
        {
            long start = stream.Position;
            int headerBudget = Math.Min(size, 1024);
            Span<byte> head = stackalloc byte[1024];
            head = head[..headerBudget];
            if (!MetadataStream.ReadExactly(stream, head))
            {
                return;
            }

            int pos = dataLengthIndicator ? 4 : 0;
            if (pos + 2 > head.Length)
            {
                return;
            }

            byte encoding = head[pos++];
            ArtworkMimeType mime;
            if (version == 2)
            {
                if (pos + 3 > head.Length)
                {
                    return;
                }

                mime = ImageProbe.MimeFromName(head.Slice(pos, 3));
                pos += 3;
            }
            else
            {
                int mimeEnd = head[pos..].IndexOf((byte)0);
                if (mimeEnd < 0)
                {
                    return;
                }

                mime = ImageProbe.MimeFromName(head.Slice(pos, mimeEnd));
                pos += mimeEnd + 1;
            }

            if (pos >= head.Length)
            {
                return;
            }

            int pictureType = head[pos++];
            int descEnd = FindTerminator(head[pos..], encoding, out int terminatorLength);
            if (descEnd < 0)
            {
                return;
            }

            pos += descEnd + terminatorLength;
            int dataLength = size - pos;
            if (dataLength <= 0 || dataLength > MetadataStream.MaxPicturePayload)
            {
                return;
            }

            var found = new PictureLocation(start + pos, dataLength, pictureType, mime, 0, 0);
            if (!Best.IsValid || (pictureType == 3 && Best.PictureType != 3))
            {
                Best = found;
            }
        }
    }
}
