using System;
using System.Collections.Generic;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Periodo de la pantalla de estadísticas.</summary>
public enum StatsPeriod : byte
{
    Week = 0,
    Month = 1,
    Year = 2,
    AllTime = 3,
}

/// <summary>Una entrada de un ranking (canción, artista o álbum).</summary>
/// <param name="Name">Título, artista o álbum.</param>
/// <param name="Detail">Artista de la canción o del álbum (vacío en el ranking de artistas).</param>
/// <param name="Plays">Reproducciones en el periodo.</param>
/// <param name="Time">Tiempo escuchado aproximado (reproducciones × duración).</param>
/// <param name="Track">Pista representativa (la propia canción, o la dueña de la carátula).</param>
/// <param name="Artwork">Carátula representativa.</param>
public sealed record RankedItem(string Name, string Detail, long Plays, TimeSpan Time, TrackId Track, ArtworkKey Artwork);

/// <summary>Resumen de escucha de un periodo.</summary>
public sealed record ListeningStats
{
    public required StatsPeriod Period { get; init; }

    /// <summary>Canciones en la biblioteca.</summary>
    public int LibraryTracks { get; init; }

    public TimeSpan LibraryDuration { get; init; }

    /// <summary>Reproducciones en el periodo.</summary>
    public long Plays { get; init; }

    /// <summary>Canciones distintas escuchadas en el periodo.</summary>
    public int DistinctTracks { get; init; }

    /// <summary>Tiempo escuchado aproximado: cada reproducción cuenta la duración completa de la pista.</summary>
    public TimeSpan ListenedTime { get; init; }

    /// <summary>Primera reproducción registrada en el historial (nulo si no hay ninguna).</summary>
    public DateTime? HistorySinceUtc { get; init; }

    public IReadOnlyList<RankedItem> TopTracks { get; init; } = [];

    public IReadOnlyList<RankedItem> TopArtists { get; init; } = [];

    public IReadOnlyList<RankedItem> TopAlbums { get; init; } = [];

    /// <summary>Inicio del periodo (nulo = todo el historial).</summary>
    public static DateTime? Since(StatsPeriod period, DateTime nowUtc) => period switch
    {
        StatsPeriod.Week => nowUtc.AddDays(-7),
        StatsPeriod.Month => nowUtc.AddDays(-30),
        StatsPeriod.Year => nowUtc.AddDays(-365),
        _ => null,
    };
}
