using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>Escritor de un formato: genera el fichero completo nuevo en <c>destination</c>.</summary>
internal interface IFormatTagWriter
{
    AudioFormat Format { get; }

    /// <summary>Lanza <see cref="TagWriteException"/> si el origen es inválido o no soportado.</summary>
    void Rewrite(Stream source, Stream destination, TagWriteModel model, CancellationToken cancellationToken);
}

/// <summary>Error controlado de reescritura (fichero corrupto o variante no soportada).</summary>
internal sealed class TagWriteException(ErrorCode error, string message) : Exception(message)
{
    public ErrorCode Error { get; } = error;
}

/// <summary>
/// FLAC: reconstruye la cadena de bloques de metadatos. Conserva STREAMINFO (primero), SEEKTABLE,
/// APPLICATION, CUESHEET y bloques desconocidos; sustituye VORBIS_COMMENT preservando claves no
/// gestionadas; sustituye o conserva PICTURE según la edición; descarta PADDING y añade 8 KiB nuevos
/// para futuras ediciones. Una etiqueta ID3v2 antepuesta (no estándar) se elimina porque sus valores
/// tendrían prioridad sobre los comentarios Vorbis editados. Los frames de audio se copian bit a bit.
/// </summary>
internal sealed class FlacTagWriter : IFormatTagWriter
{
    private const int BlockStreamInfo = 0;
    private const int BlockPadding = 1;
    private const int BlockVorbisComment = 4;
    private const int BlockPicture = 6;
    private const int MaxBlocks = 1024;
    private const int PaddingLength = 8192;

    public AudioFormat Format => AudioFormat.Flac;

    public void Rewrite(Stream source, Stream destination, TagWriteModel model, CancellationToken cancellationToken)
    {
        source.Position = 0;
        StreamCopy.SkipLeadingId3v2(source);
        Span<byte> header = stackalloc byte[4];
        if (!MetadataStream.ReadExactly(source, header) || !header.SequenceEqual("fLaC"u8))
        {
            throw new TagWriteException(ErrorCode.CorruptFile, "missing fLaC marker");
        }

        var blocks = new List<(int Type, byte[] Data)>(8);
        VorbisCommentBuilder.Existing? existing = null;
        int commentIndex = -1;
        bool last = false;
        for (int i = 0; i < MaxBlocks && !last; i++)
        {
            if (!MetadataStream.ReadExactly(source, header))
            {
                throw new TagWriteException(ErrorCode.TruncatedFile, "metadata block header");
            }

            last = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            if (type == 127 || source.Position + length > source.Length)
            {
                throw new TagWriteException(ErrorCode.CorruptFile, "invalid metadata block");
            }

            if (i == 0 && type != BlockStreamInfo)
            {
                throw new TagWriteException(ErrorCode.CorruptFile, "STREAMINFO must be first");
            }

            switch (type)
            {
                case BlockPadding:
                    MetadataStream.Skip(source, length);
                    break;
                case BlockPicture when model.ReplacesPictures:
                    MetadataStream.Skip(source, length);
                    break;
                case BlockVorbisComment:
                {
                    byte[] data = ReadBlock(source, length);
                    existing ??= VorbisCommentBuilder.Parse(data);
                    if (commentIndex < 0)
                    {
                        commentIndex = blocks.Count;
                        blocks.Add((BlockVorbisComment, []));
                    }

                    break;
                }

                default:
                    blocks.Add((type, ReadBlock(source, length)));
                    break;
            }
        }

        if (!last)
        {
            throw new TagWriteException(ErrorCode.CorruptFile, "unterminated metadata");
        }

        byte[] comment = VorbisCommentBuilder.Build(existing, model, includePictures: false);
        if (comment.Length > TagWriteModel.MaxFlacBlockLength)
        {
            throw new TagWriteException(ErrorCode.InvalidArgument, "tags larger than 16 MiB");
        }

        if (commentIndex < 0)
        {
            commentIndex = 1;
            blocks.Insert(1, (BlockVorbisComment, []));
        }

        blocks[commentIndex] = (BlockVorbisComment, comment);
        if (model.FlacPictureBlock is { } picture)
        {
            blocks.Insert(commentIndex + 1, (BlockPicture, picture));
        }

        long audioStart = source.Position;
        destination.Write("fLaC"u8);
        foreach ((int type, byte[] data) in blocks)
        {
            WriteBlockHeader(destination, type, data.Length, isLast: false);
            destination.Write(data);
        }

        WriteBlockHeader(destination, BlockPadding, PaddingLength, isLast: true);
        Span<byte> zeros = stackalloc byte[1024];
        zeros.Clear();
        for (int written = 0; written < PaddingLength; written += zeros.Length)
        {
            destination.Write(zeros);
        }

        source.Position = audioStart;
        long expected = source.Length - audioStart;
        if (StreamCopy.Copy(source, destination, expected, cancellationToken) != expected)
        {
            throw new TagWriteException(ErrorCode.IoError, "short read while copying audio frames");
        }
    }

    private static byte[] ReadBlock(Stream source, int length)
    {
        byte[] data = new byte[length];
        if (!MetadataStream.ReadExactly(source, data))
        {
            throw new TagWriteException(ErrorCode.TruncatedFile, "metadata block body");
        }

        return data;
    }

    private static void WriteBlockHeader(Stream destination, int type, int length, bool isLast)
    {
        Span<byte> h = stackalloc byte[4];
        h[0] = (byte)((isLast ? 0x80 : 0) | type);
        h[1] = (byte)(length >> 16);
        h[2] = (byte)(length >> 8);
        h[3] = (byte)length;
        destination.Write(h);
    }
}
