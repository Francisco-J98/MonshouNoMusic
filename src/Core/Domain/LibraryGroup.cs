using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Agrupación de la biblioteca para las vistas de Álbumes, Artistas y Géneros (Fase 4).</summary>
public enum LibraryGroupKind : byte
{
    Album = 0,
    Artist = 1,
    Genre = 2,

    /// <summary>Carpeta del almacenamiento que contiene canciones directamente.</summary>
    Folder = 3,
}

/// <summary>
/// Un álbum, artista o género con sus totales.
/// </summary>
/// <param name="Kind">Tipo de agrupación.</param>
/// <param name="Name">Nombre del álbum/artista/género (clave de filtro para <see cref="TrackQuery"/>).</param>
/// <param name="Artist">Artista del álbum (vacío para artistas y géneros).</param>
/// <param name="TrackCount">Número de pistas.</param>
/// <param name="Duration">Duración total.</param>
/// <param name="Artwork">Carátula representativa.</param>
/// <param name="ArtworkTrack">Pista de la que se extrae esa carátula.</param>
public sealed record LibraryGroup(
    LibraryGroupKind Kind,
    string Name,
    string Artist,
    int TrackCount,
    TimeSpan Duration,
    ArtworkKey Artwork,
    TrackId ArtworkTrack)
{
    /// <summary>
    /// Solo carpetas: ruta completa con «/» como separador y terminada en «/» (clave de
    /// <see cref="TrackQuery.DirectoryFilter"/>). <see cref="Name"/> es el nombre de la carpeta y
    /// <see cref="Artist"/> la ruta que la contiene.
    /// </summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Consulta de pistas que pertenecen a este grupo.</summary>
    public TrackQuery ToQuery() => Kind switch
    {
        LibraryGroupKind.Folder => TrackQuery.All with { DirectoryFilter = Path, SortBy = TrackField.FilePath },
        LibraryGroupKind.Album => TrackQuery.All with { AlbumFilter = Name, ArtistFilter = Artist.Length > 0 ? Artist : null, SortBy = TrackField.TrackNumber, Direction = SortDirection.Ascending },
        LibraryGroupKind.Artist => TrackQuery.All with { ArtistFilter = Name, SortBy = TrackField.Album },
        _ => TrackQuery.All with { GenreFilter = Name, SortBy = TrackField.Artist },
    };
}
