using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Ogg Vorbis: sustituye el paquete de comentarios (cabecera 2) y repagina las cabeceras 2 y 3.
/// La cabecera de identificación (página 0) y todas las páginas de audio se copian tal cual; a las
/// del mismo flujo lógico solo se les corrige el número de secuencia y el CRC. Las páginas de otros
/// flujos encadenados (tras EOS) se copian sin cambios. Flujos multiplexados durante las cabeceras
/// (p. ej. Ogg Skeleton) no se soportan y se rechazan sin tocar el fichero.
/// </summary>
internal sealed class OggVorbisTagWriter : IFormatTagWriter
{
    private const int MaxPageLength = 27 + 255 + (255 * 255);
    private const int MaxHeaderPackets = 64 << 20;

    public AudioFormat Format => AudioFormat.OggVorbis;

    public void Rewrite(Stream source, Stream destination, TagWriteModel model, CancellationToken cancellationToken)
    {
        source.Position = 0;
        byte[] page = ArrayPool<byte>.Shared.Rent(MaxPageLength);
        try
        {
            // ---- Página 0: identificación (debe contener solo ese paquete).
            int length = ReadPage(source, page);
            if (length <= 0 || (page[5] & 0x02) == 0)
            {
                throw new TagWriteException(ErrorCode.CorruptFile, "missing BOS page");
            }

            uint serial = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(14));
            int segments = page[26];
            ReadOnlySpan<byte> body = page.AsSpan(27 + segments, length - 27 - segments);
            if (body.Length < 7 || body[0] != 1 || !body.Slice(1, 6).SequenceEqual("vorbis"u8) || page[26 + segments] == 255)
            {
                throw new TagWriteException(ErrorCode.UnsupportedFormat, "not a Vorbis stream");
            }

            destination.Write(page, 0, length);
            uint originalSequence = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(18));

            // ---- Cabeceras 2 (comentarios) y 3 (setup), que pueden ocupar varias páginas.
            var comment = new ArrayBufferWriter<byte>(4096);
            var setup = new ArrayBufferWriter<byte>(8192);
            int packetIndex = 0; // 0 = comentarios, 1 = setup, 2 = terminado
            uint lastHeaderSequence = originalSequence;
            while (packetIndex < 2)
            {
                cancellationToken.ThrowIfCancellationRequested();
                length = ReadPage(source, page);
                if (length <= 0)
                {
                    throw new TagWriteException(ErrorCode.TruncatedFile, "header pages");
                }

                if (BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(14)) != serial)
                {
                    throw new TagWriteException(ErrorCode.NotSupported, "multiplexed Ogg streams");
                }

                lastHeaderSequence = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(18));
                segments = page[26];
                int offset = 27 + segments;
                for (int s = 0; s < segments; s++)
                {
                    int lace = page[27 + s];
                    if (packetIndex >= 2)
                    {
                        throw new TagWriteException(ErrorCode.NotSupported, "audio data shares a page with the setup header");
                    }

                    ArrayBufferWriter<byte> target = packetIndex == 0 ? comment : setup;
                    target.Write(page.AsSpan(offset, lace));
                    offset += lace;
                    if (target.WrittenCount > MaxHeaderPackets)
                    {
                        throw new TagWriteException(ErrorCode.CorruptFile, "header packet too large");
                    }

                    if (lace < 255)
                    {
                        packetIndex++;
                    }
                }
            }

            ReadOnlySpan<byte> oldComment = comment.WrittenSpan;
            if (oldComment.Length < 7 || oldComment[0] != 3 || !oldComment.Slice(1, 6).SequenceEqual("vorbis"u8))
            {
                throw new TagWriteException(ErrorCode.CorruptFile, "invalid comment header");
            }

            if (setup.WrittenCount < 7 || setup.WrittenSpan[0] != 5)
            {
                throw new TagWriteException(ErrorCode.CorruptFile, "invalid setup header");
            }

            VorbisCommentBuilder.Existing existing = VorbisCommentBuilder.Parse(oldComment[7..]);
            byte[] newBody = VorbisCommentBuilder.Build(existing, model, includePictures: true);
            byte[] newComment = new byte[7 + newBody.Length + 1];
            newComment[0] = 3;
            "vorbis"u8.CopyTo(newComment.AsSpan(1));
            newBody.CopyTo(newComment.AsSpan(7));
            newComment[^1] = 1; // framing bit

            uint sequence = originalSequence + 1;
            sequence = WritePackets(destination, serial, sequence, newComment, setup.WrittenSpan, page);
            uint delta = sequence - (lastHeaderSequence + 1);

            // ---- Resto de páginas: se renumeran las del mismo flujo.
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                length = ReadPage(source, page);
                if (length == 0)
                {
                    break;
                }

                if (length < 0)
                {
                    throw new TagWriteException(ErrorCode.CorruptFile, "invalid audio page");
                }

                if (delta != 0 && BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(14)) == serial)
                {
                    uint seq = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(18));
                    BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), seq + delta);
                    OggCrc.Stamp(page.AsSpan(0, length));
                }

                destination.Write(page, 0, length);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(page);
        }
    }

    /// <summary>
    /// Lee una página completa en <paramref name="page"/>. Devuelve su longitud, 0 en EOF limpio o -1
    /// si la página es inválida. Verifica el CRC para no propagar corrupción.
    /// </summary>
    private static int ReadPage(Stream source, byte[] page)
    {
        int read = source.ReadAtLeast(page.AsSpan(0, 27), 27, throwOnEndOfStream: false);
        if (read == 0)
        {
            return 0;
        }

        if (read < 27 || !page.AsSpan(0, 4).SequenceEqual("OggS"u8) || page[4] != 0)
        {
            return -1;
        }

        int segments = page[26];
        if (source.ReadAtLeast(page.AsSpan(27, segments), segments, throwOnEndOfStream: false) < segments)
        {
            return -1;
        }

        int bodyLength = 0;
        for (int i = 0; i < segments; i++)
        {
            bodyLength += page[27 + i];
        }

        int total = 27 + segments + bodyLength;
        if (source.ReadAtLeast(page.AsSpan(27 + segments, bodyLength), bodyLength, throwOnEndOfStream: false) < bodyLength)
        {
            return -1;
        }

        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(22));
        if (OggCrc.Compute(page.AsSpan(0, total)) != stored)
        {
            return -1;
        }

        return total;
    }

    /// <summary>Pagina dos paquetes consecutivos (comentarios + setup) cerrando página tras el setup.</summary>
    private static uint WritePackets(Stream destination, uint serial, uint sequence, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, byte[] scratch)
    {
        // Tabla de lacing de ambos paquetes.
        var lacing = new List<byte>((first.Length / 255) + (second.Length / 255) + 4);
        AppendLacing(lacing, first.Length);
        AppendLacing(lacing, second.Length);

        int segmentIndex = 0;
        long dataOffset = 0; // sobre la concatenación first+second
        bool continued = false;
        while (segmentIndex < lacing.Count)
        {
            int count = Math.Min(255, lacing.Count - segmentIndex);
            int bodyLength = 0;
            bool packetEnds = false;
            for (int i = 0; i < count; i++)
            {
                byte lace = lacing[segmentIndex + i];
                bodyLength += lace;
                if (lace < 255)
                {
                    packetEnds = true;
                }
            }

            Span<byte> p = scratch.AsSpan(0, 27 + count + bodyLength);
            "OggS"u8.CopyTo(p);
            p[4] = 0;
            p[5] = (byte)(continued ? 0x01 : 0x00);
            // Granule 0 en páginas donde termina un paquete de cabecera; -1 si ninguno termina.
            BinaryPrimitives.WriteInt64LittleEndian(p[6..], packetEnds ? 0 : -1);
            BinaryPrimitives.WriteUInt32LittleEndian(p[14..], serial);
            BinaryPrimitives.WriteUInt32LittleEndian(p[18..], sequence++);
            BinaryPrimitives.WriteUInt32LittleEndian(p[22..], 0);
            p[26] = (byte)count;
            for (int i = 0; i < count; i++)
            {
                p[27 + i] = lacing[segmentIndex + i];
            }

            Span<byte> body = p[(27 + count)..];
            for (int i = 0; i < bodyLength; i++)
            {
                long index = dataOffset + i;
                body[i] = index < first.Length ? first[(int)index] : second[(int)(index - first.Length)];
            }

            OggCrc.Stamp(p);
            destination.Write(p);
            dataOffset += bodyLength;
            continued = lacing[segmentIndex + count - 1] == 255;
            segmentIndex += count;
        }

        return sequence;
    }

    private static void AppendLacing(List<byte> lacing, int length)
    {
        int remaining = length;
        while (remaining >= 255)
        {
            lacing.Add(255);
            remaining -= 255;
        }

        lacing.Add((byte)remaining);
    }
}

/// <summary>CRC-32 de Ogg (polinomio 0x04C11DB7, sin reflexión, valor inicial 0).</summary>
internal static class OggCrc
{
    private static readonly uint[] s_table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (int i = 0; i < page.Length; i++)
        {
            byte b = i is >= 22 and < 26 ? (byte)0 : page[i];
            crc = (crc << 8) ^ s_table[(byte)((crc >> 24) ^ b)];
        }

        return crc;
    }

    /// <summary>Calcula y escribe el CRC en el campo de la cabecera.</summary>
    public static void Stamp(Span<byte> page)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], Compute(page));
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int j = 0; j < 8; j++)
            {
                r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            }

            table[i] = r;
        }

        return table;
    }
}
