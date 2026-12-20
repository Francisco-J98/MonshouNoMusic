using System;
using System.Collections.Generic;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Regla de una playlist inteligente.</summary>
public sealed record SmartPlaylistRule(TrackField Field, SmartRuleOperator Operator, string Value);

/// <summary>Definición de una playlist inteligente (se evalúa como consulta SQL parametrizada).</summary>
public sealed record SmartPlaylistDefinition
{
    public SmartMatchMode MatchMode { get; init; } = SmartMatchMode.All;
    public IReadOnlyList<SmartPlaylistRule> Rules { get; init; } = [];
    public TrackField SortBy { get; init; } = TrackField.Title;
    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;

    /// <summary>Límite de pistas (0 = sin límite).</summary>
    public int Limit { get; init; }
}

/// <summary>Playlist manual o inteligente.</summary>
public sealed record Playlist
{
    public required PlaylistId Id { get; init; }
    public required string Name { get; init; }
    public PlaylistKind Kind { get; init; } = PlaylistKind.Manual;

    /// <summary>Solo para <see cref="PlaylistKind.Smart"/>.</summary>
    public SmartPlaylistDefinition? SmartDefinition { get; init; }

    public int TrackCount { get; init; }
    public TimeSpan TotalDuration { get; init; }
    public ArtworkKey Artwork { get; init; } = ArtworkKey.None;
    public DateTime CreatedUtc { get; init; }
    public DateTime ModifiedUtc { get; init; }
}
