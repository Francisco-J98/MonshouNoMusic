using System;
using System.IO;
using System.Threading;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// MP3: sustituye las etiquetas ID3v2 iniciales por una ID3v2.4 nueva (conservando frames no
/// gestionados), copia los frames MPEG intactos y, si el fichero ya tenía ID3v1 al final, lo
/// actualiza con los nuevos valores (truncados a 30 caracteres Latin-1) para que reproductores
/// antiguos no muestren datos desfasados. APEv2 u otras etiquetas finales se conservan.
/// </summary>
internal sealed class Mp3TagWriter : IFormatTagWriter
{
    private const int Id3v1Length = 128;

    public AudioFormat Format => AudioFormat.Mp3;

    public void Rewrite(Stream source, Stream destination, TagWriteModel model, CancellationToken cancellationToken)
    {
        source.Position = 0;
        var preserved = Id3v2TagBuilder.ReadPreserved(source, keepPictures: !model.ReplacesPictures);
        source.Position = 0;
        long audioStart = StreamCopy.SkipLeadingId3v2(source);
        long audioEnd = source.Length;
        bool hasV1 = false;
        if (audioEnd - audioStart >= Id3v1Length)
        {
            Span<byte> tagMarker = stackalloc byte[3];
            source.Position = audioEnd - Id3v1Length;
            if (MetadataStream.ReadExactly(source, tagMarker) && tagMarker.SequenceEqual("TAG"u8))
            {
                hasV1 = true;
                audioEnd -= Id3v1Length;
            }
        }

        // Comprobación mínima de que tras la etiqueta hay audio MPEG reconocible.
        source.Position = audioStart;
        Span<byte> probe = stackalloc byte[4];
        if (!MetadataStream.ReadExactly(source, probe))
        {
            throw new TagWriteException(ErrorCode.TruncatedFile, "no audio after ID3v2");
        }

        byte[] tag = Id3v2TagBuilder.Build(model, preserved);
        destination.Write(tag);
        source.Position = audioStart;
        long expected = audioEnd - audioStart;
        if (StreamCopy.Copy(source, destination, expected, cancellationToken) != expected)
        {
            throw new TagWriteException(ErrorCode.IoError, "short read while copying MPEG frames");
        }

        if (hasV1)
        {
            destination.Write(BuildId3v1(model.Metadata));
        }
    }

    /// <summary>ID3v1.1: 30+30+30+4+28+0+pista+género.</summary>
    internal static byte[] BuildId3v1(TrackMetadata m)
    {
        byte[] tag = new byte[Id3v1Length];
        "TAG"u8.CopyTo(tag);
        Latin1(m.Title, tag.AsSpan(3, 30));
        Latin1(m.Artist, tag.AsSpan(33, 30));
        Latin1(m.Album, tag.AsSpan(63, 30));
        Latin1(TagWriteModel.YearText(m.Year), tag.AsSpan(93, 4));
        Latin1(m.Comment, tag.AsSpan(97, 28));
        tag[125] = 0;
        tag[126] = m.TrackNumber is > 0 and <= 255 ? (byte)m.TrackNumber : (byte)0; // no cabe: mejor sin número que con otro
        tag[127] = GenreIndex(m.Genre);
        return tag;
    }

    private static void Latin1(string value, Span<byte> destination)
    {
        destination.Clear();
        int n = Math.Min(value.Length, destination.Length);
        for (int i = 0; i < n; i++)
        {
            char c = value[i];
            destination[i] = c <= 0xFF && !char.IsControl(c) ? (byte)c : (byte)'?';
        }
    }

    private static byte GenreIndex(string genre)
    {
        if (genre.Length == 0)
        {
            return 255;
        }

        string[] genres = TagAccumulator.Id3v1Genres;
        for (int i = 0; i < genres.Length; i++)
        {
            if (genres[i].Equals(genre, StringComparison.OrdinalIgnoreCase))
            {
                return (byte)i;
            }
        }

        return 255;
    }
}
