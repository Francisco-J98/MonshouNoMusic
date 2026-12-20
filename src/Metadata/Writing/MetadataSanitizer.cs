using System;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Validación y saneado de metadatos introducidos por el usuario antes de escribirlos:
/// elimina caracteres de control y nulos (que romperían ID3/Vorbis), recorta espacios,
/// limita longitudes y normaliza números fuera de rango.
/// </summary>
public static class MetadataSanitizer
{
    public const int MaxFieldLength = 1024;
    public const int MaxLyricsLength = 256 * 1024;
    public const int MinYear = 1000;
    public const int MaxYear = 2999;
    public const int MaxTrackNumber = 9999;

    /// <summary>Valida rangos; devuelve <see cref="ErrorCode.InvalidArgument"/> con el campo culpable.</summary>
    public static Result Validate(TrackMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.Year != 0 && (metadata.Year < MinYear || metadata.Year > MaxYear))
        {
            return Result.Fail(ErrorCode.InvalidArgument, "year");
        }

        if (metadata.TrackNumber is < 0 or > MaxTrackNumber || metadata.TrackTotal is < 0 or > MaxTrackNumber)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "track");
        }

        if (metadata.DiscNumber is < 0 or > MaxTrackNumber || metadata.DiscTotal is < 0 or > MaxTrackNumber)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "disc");
        }

        if (metadata.TrackTotal > 0 && metadata.TrackNumber > metadata.TrackTotal)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "track > total");
        }

        if (metadata.DiscTotal > 0 && metadata.DiscNumber > metadata.DiscTotal)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "disc > total");
        }

        return Result.Ok;
    }

    public static TrackMetadata Sanitize(TrackMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata with
        {
            Title = Text(metadata.Title, MaxFieldLength, multiline: false),
            Artist = Text(metadata.Artist, MaxFieldLength, multiline: false),
            AlbumArtist = Text(metadata.AlbumArtist, MaxFieldLength, multiline: false),
            Album = Text(metadata.Album, MaxFieldLength, multiline: false),
            Genre = Text(metadata.Genre, MaxFieldLength, multiline: false),
            Composer = Text(metadata.Composer, MaxFieldLength, multiline: false),
            Comment = Text(metadata.Comment, MaxFieldLength * 8, multiline: true),
            Lyrics = Text(metadata.Lyrics, MaxLyricsLength, multiline: true),
            Year = metadata.Year is >= MinYear and <= MaxYear ? metadata.Year : 0,
            TrackNumber = Math.Clamp(metadata.TrackNumber, 0, MaxTrackNumber),
            TrackTotal = Math.Clamp(metadata.TrackTotal, 0, MaxTrackNumber),
            DiscNumber = Math.Clamp(metadata.DiscNumber, 0, MaxTrackNumber),
            DiscTotal = Math.Clamp(metadata.DiscTotal, 0, MaxTrackNumber),
        };
    }

    /// <summary>Quita controles (salvo saltos de línea en campos multilínea), normaliza CRLF y recorta.</summary>
    public static string Text(string? value, int maxLength, bool multiline) => TextSanitizer.Clean(value, maxLength, multiline);
}
