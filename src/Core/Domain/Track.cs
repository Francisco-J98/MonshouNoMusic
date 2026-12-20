using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Estadísticas de uso locales de una pista.</summary>
public readonly record struct TrackStats(int PlayCount, int SkipCount, DateTime? LastPlayedUtc, byte Rating, bool IsFavorite)
{
    public static readonly TrackStats Empty = new(0, 0, null, 0, false);
}

/// <summary>
/// Pista de la biblioteca. Entidad inmutable (los cambios generan una nueva instancia
/// mediante <c>with</c>) para poder compartirse entre hilos sin bloqueos.
/// </summary>
public sealed record Track
{
    public required TrackId Id { get; init; }
    public required StorageLocation Location { get; init; }
    public required TrackMetadata Metadata { get; init; }
    public AudioProperties Audio { get; init; } = AudioProperties.Unknown;
    public ReplayGainInfo ReplayGain { get; init; } = ReplayGainInfo.None;
    public ArtworkKey Artwork { get; init; } = ArtworkKey.None;
    public TrackStats Stats { get; init; } = TrackStats.Empty;

    public long FileSizeBytes { get; init; }
    public DateTime FileModifiedUtc { get; init; }
    public DateTime DateAddedUtc { get; init; }

    /// <summary>Ruta de letra sincronizada <c>.lrc</c> asociada, si existe.</summary>
    public string? LyricsFilePath { get; init; }

    public LibraryFolderId FolderId { get; init; }

    public string DisplayTitle => Metadata.DisplayTitle(new string(Location.FileNameWithoutExtension));
}
