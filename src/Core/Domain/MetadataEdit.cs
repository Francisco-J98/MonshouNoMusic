using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Qué hacer con la carátula embebida al reescribir los tags.</summary>
public enum ArtworkEditKind : byte
{
    /// <summary>Conservar las imágenes embebidas tal cual.</summary>
    Keep = 0,
    /// <summary>Sustituir todas las imágenes por una portada frontal nueva.</summary>
    Replace = 1,
    /// <summary>Eliminar todas las imágenes embebidas.</summary>
    Remove = 2,
}

/// <summary>
/// Cambio de carátula. Para <see cref="ArtworkEditKind.Replace"/>, <see cref="Data"/> contiene una
/// imagen JPEG/PNG ya codificada (el editor/recortador la produce) con sus dimensiones reales.
/// </summary>
public readonly record struct ArtworkEdit(ArtworkEditKind Kind, ReadOnlyMemory<byte> Data, ArtworkMimeType MimeType, int Width, int Height)
{
    public static ArtworkEdit Keep => default;

    public static ArtworkEdit Remove => new(ArtworkEditKind.Remove, ReadOnlyMemory<byte>.Empty, ArtworkMimeType.Unknown, 0, 0);

    public static ArtworkEdit Replace(ReadOnlyMemory<byte> data, ArtworkMimeType mimeType, int width, int height) =>
        new(ArtworkEditKind.Replace, data, mimeType, width, height);

    public bool IsKeep => Kind == ArtworkEditKind.Keep;
}

/// <summary>Petición completa de escritura de tags.</summary>
public sealed record TagEdit(TrackMetadata Metadata, ArtworkEdit Artwork);

/// <summary>
/// Edición parcial para varias pistas a la vez: solo se aplican los campos no nulos
/// (p. ej. fijar álbum y año a un disco entero sin tocar títulos ni números de pista).
/// </summary>
public sealed record TrackMetadataPatch
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Album { get; init; }
    public string? Genre { get; init; }
    public string? Composer { get; init; }
    public string? Comment { get; init; }
    public int? Year { get; init; }
    public int? TrackTotal { get; init; }
    public int? DiscNumber { get; init; }
    public int? DiscTotal { get; init; }
    public string? Lyrics { get; init; }

    public bool IsEmpty =>
        Title is null && Artist is null && AlbumArtist is null && Album is null && Genre is null && Composer is null &&
        Comment is null && Year is null && TrackTotal is null && DiscNumber is null && DiscTotal is null && Lyrics is null;

    public TrackMetadata ApplyTo(TrackMetadata source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source with
        {
            Title = Title ?? source.Title,
            Artist = Artist ?? source.Artist,
            AlbumArtist = AlbumArtist ?? source.AlbumArtist,
            Album = Album ?? source.Album,
            Genre = Genre ?? source.Genre,
            Composer = Composer ?? source.Composer,
            Comment = Comment ?? source.Comment,
            Year = Year ?? source.Year,
            TrackTotal = TrackTotal ?? source.TrackTotal,
            DiscNumber = DiscNumber ?? source.DiscNumber,
            DiscTotal = DiscTotal ?? source.DiscTotal,
            Lyrics = Lyrics ?? source.Lyrics,
        };
    }
}
