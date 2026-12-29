using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// WAV (RIFF): copia todos los chunks salvo <c>LIST/INFO</c> e <c>id3 </c>, y añade al final un
/// <c>LIST/INFO</c> nuevo (compatibilidad con Explorer y software clásico) y un chunk <c>id3 </c> con
/// ID3v2.4 completo (álbum-artista, letra, carátula). Corrige un tamaño de <c>data</c> inválido
/// (0 o 0xFFFFFFFF en grabaciones en streaming). RF64 / ficheros &gt; 4 GiB no se soportan.
/// </summary>
internal sealed class WavTagWriter : IFormatTagWriter
{
    /// <summary>Deja sitio para los dos chunks que añade este escritor (LIST/INFO e id3).</summary>
    private const int MaxChunks = WavMetadataParser.MaxChunks - 2;

    public AudioFormat Format => AudioFormat.Wav;

    public void Rewrite(Stream source, Stream destination, TagWriteModel model, CancellationToken cancellationToken)
    {
        source.Position = 0;
        Span<byte> riff = stackalloc byte[12];
        if (!MetadataStream.ReadExactly(source, riff) || !riff[8..].SequenceEqual("WAVE"u8))
        {
            throw new TagWriteException(ErrorCode.CorruptFile, "not RIFF/WAVE");
        }

        if (!riff[..4].SequenceEqual("RIFF"u8))
        {
            throw new TagWriteException(ErrorCode.NotSupported, "RF64/RIFX");
        }

        // Primera pasada: inventario de chunks (posición, tamaño) y frames ID3 a conservar.
        var chunks = new List<(long Offset, uint Size, bool Keep)>(16);
        List<Id3v2TagBuilder.Frame>? preserved = null;
        bool sawFmt = false;
        bool sawData = false;
        Span<byte> head = stackalloc byte[12];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long offset = source.Position;
            if (offset + 8 > source.Length)
            {
                break;
            }

            if (!MetadataStream.ReadExactly(source, head[..8]))
            {
                break;
            }

            ReadOnlySpan<byte> id = head[..4];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (size == 0 && id.SequenceEqual("\0\0\0\0"u8))
            {
                continue; // relleno con ceros tras los datos: no es un chunk y no se copia
            }

            if (chunks.Count >= MaxChunks)
            {
                throw new TagWriteException(ErrorCode.NotSupported, "too many RIFF chunks");
            }

            long remaining = source.Length - offset - 8;
            bool isData = id.SequenceEqual("data"u8);
            if (size > remaining)
            {
                if (!isData)
                {
                    break; // chunk final truncado (basura tras los datos): se descarta
                }

                size = (uint)Math.Min(remaining & ~1L, uint.MaxValue - 1);
            }

            bool keep = true;
            if (id.SequenceEqual("fmt "u8))
            {
                sawFmt = true;
            }
            else if (isData)
            {
                sawData = true;
            }
            else if (id.SequenceEqual("LIST"u8) && size >= 4)
            {
                Span<byte> listType = head[8..12];
                keep = !(MetadataStream.ReadExactly(source, listType) && listType.SequenceEqual("INFO"u8));
            }
            else if (id.SequenceEqual("id3 "u8) || id.SequenceEqual("ID3 "u8))
            {
                keep = false;
                long tagStart = source.Position;
                preserved ??= Id3v2TagBuilder.ReadPreserved(source, keepPictures: !model.ReplacesPictures);
                source.Position = tagStart;
            }

            chunks.Add((offset, size, keep));
            long next = offset + 8 + size + (size & 1);
            if (next > source.Length)
            {
                break;
            }

            source.Position = next;
        }

        if (!sawFmt || !sawData)
        {
            throw new TagWriteException(ErrorCode.CorruptFile, "missing fmt/data chunk");
        }

        byte[] info = BuildInfoList(model.Metadata);
        byte[] id3 = Id3v2TagBuilder.Build(model, preserved, padding: 0);
        long body = 4;
        foreach ((long _, uint size, bool keep) in chunks)
        {
            if (keep)
            {
                body += 8 + (long)size + (size & 1);
            }
        }

        body += info.Length;
        body += 8 + id3.Length + (id3.Length & 1);
        if (body > uint.MaxValue)
        {
            throw new TagWriteException(ErrorCode.NotSupported, "WAV larger than 4 GiB");
        }

        Span<byte> header = stackalloc byte[12];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)body);
        "WAVE"u8.CopyTo(header[8..]);
        destination.Write(header);

        foreach ((long offset, uint size, bool keep) in chunks)
        {
            if (!keep)
            {
                continue;
            }

            source.Position = offset;
            if (!MetadataStream.ReadExactly(source, head[..8]))
            {
                throw new TagWriteException(ErrorCode.TruncatedFile, "chunk header");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(head[4..], size); // tamaño corregido
            destination.Write(head[..8]);
            if (StreamCopy.Copy(source, destination, size, cancellationToken) != size)
            {
                throw new TagWriteException(ErrorCode.IoError, "short read while copying chunk");
            }

            if ((size & 1) != 0)
            {
                destination.WriteByte(0);
            }
        }

        destination.Write(info);
        Span<byte> id3Header = stackalloc byte[8];
        "id3 "u8.CopyTo(id3Header);
        BinaryPrimitives.WriteUInt32LittleEndian(id3Header[4..], (uint)id3.Length);
        destination.Write(id3Header);
        destination.Write(id3);
        if ((id3.Length & 1) != 0)
        {
            destination.WriteByte(0);
        }
    }

    /// <summary>LIST/INFO con textos UTF-8 terminados en nulo y alineados a 2 bytes.</summary>
    internal static byte[] BuildInfoList(TrackMetadata m)
    {
        using var ms = new MemoryStream(512);
        ms.Write("LIST"u8);
        ms.Write(stackalloc byte[4]);
        ms.Write("INFO"u8);
        WriteInfo(ms, "INAM", m.Title);
        WriteInfo(ms, "IART", m.Artist);
        WriteInfo(ms, "IPRD", m.Album);
        WriteInfo(ms, "IGNR", m.Genre);
        WriteInfo(ms, "IMUS", m.Composer);
        WriteInfo(ms, "ICRD", TagWriteModel.YearText(m.Year));
        WriteInfo(ms, "ITRK", TagWriteModel.NumberPair(m.TrackNumber, 0));
        WriteInfo(ms, "ICMT", m.Comment);
        WriteInfo(ms, "ISFT", "Monshou No Music");
        byte[] list = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4), (uint)(list.Length - 8));
        return list;
    }

    private static void WriteInfo(Stream stream, string id, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        byte[] text = Encoding.UTF8.GetBytes(value);
        int length = text.Length + 1;
        Span<byte> h = stackalloc byte[8];
        Encoding.ASCII.GetBytes(id, h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)length);
        stream.Write(h);
        stream.Write(text);
        stream.WriteByte(0);
        if ((length & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }
}
