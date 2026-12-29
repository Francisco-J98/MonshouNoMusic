using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Events;

/// <summary>La pista actual cambió (incluye transiciones gapless/crossfade).</summary>
public readonly record struct TrackChangedEvent(TrackId Previous, TrackId Current, int QueueIndex, bool IsAutomaticTransition);

public readonly record struct PlaybackStateChangedEvent(PlaybackState Previous, PlaybackState Current, ErrorCode Error);

/// <summary>Comando de transporte proveniente de cualquier origen.</summary>
public readonly record struct MediaCommandEvent(MediaCommand Command, MediaCommandSource Source, double ArgumentSeconds);

public readonly record struct AudioFocusChangedEvent(AudioFocusChange Change);

public readonly record struct QueueChangedEvent(int Length, int CurrentIndex);

public readonly record struct LibraryScanProgressEvent(LibraryScanProgress Progress);

/// <summary>La biblioteca cambió (escaneo, edición, borrado). <see cref="TrackId"/> None = cambio masivo.</summary>
public readonly record struct LibraryChangedEvent(TrackId TrackId, LibraryChangeKind Kind);

public enum LibraryChangeKind : byte
{
    Bulk = 0,
    Added = 1,
    Updated = 2,
    Removed = 3,
    Moved = 4,
}

public readonly record struct FileOperationCompletedEvent(FileOperationKind Kind, TrackId TrackId, ErrorCode Error);

public readonly record struct ThemeChangedEvent(ThemeMode Mode, uint AccentRgba, bool FromArtwork);

public readonly record struct LayoutChangedEvent(LayoutMode Previous, LayoutMode Current);

public readonly record struct PermissionChangedEvent(PermissionStatus AudioRead);

/// <summary>Una carátula solicitada a la caché ya está disponible (o falló) en el tamaño indicado.</summary>
public readonly record struct ArtworkLoadedEvent(ArtworkKey Key, int SizePx, bool Success);

/// <summary>Cambio en playlists. <see cref="PlaylistId"/> None = cambio masivo.</summary>
public readonly record struct PlaylistChangedEvent(PlaylistId PlaylistId, PlaylistChangeKind Kind);

public enum PlaylistChangeKind : byte
{
    Bulk = 0,
    Created = 1,
    Renamed = 2,
    Deleted = 3,
    ContentChanged = 4,
    RulesChanged = 5,
}

/// <summary>La letra .lrc de una pista se guardó o eliminó.</summary>
public readonly record struct LyricsChangedEvent(TrackId TrackId);
