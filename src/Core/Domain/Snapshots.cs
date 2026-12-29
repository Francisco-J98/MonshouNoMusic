using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>
/// Instantánea del estado de reproducción (struct sin asignaciones). La UI la consulta cada
/// frame para pintar progreso, sin necesidad de eventos.
/// </summary>
public readonly record struct PlaybackSnapshot(
    PlaybackState State,
    TrackId CurrentTrack,
    double PositionSeconds,
    double DurationSeconds,
    float VolumeLinear,
    RepeatMode Repeat,
    ShuffleMode Shuffle,
    int QueueIndex,
    int QueueLength)
{
    public static readonly PlaybackSnapshot Idle = new(PlaybackState.Stopped, TrackId.None, 0, 0, 1f, RepeatMode.Off, ShuffleMode.Off, -1, 0);

    public double Progress01 => DurationSeconds > 0 ? Math.Clamp(PositionSeconds / DurationSeconds, 0, 1) : 0;
}

/// <summary>Progreso de un escaneo de biblioteca.</summary>
public readonly record struct LibraryScanProgress(
    LibraryScanPhase Phase,
    int FilesDiscovered,
    int FilesProcessed,
    int TracksAdded,
    int TracksUpdated,
    int TracksRemoved,
    int Errors)
{
    public float Fraction => FilesDiscovered > 0 ? (float)FilesProcessed / FilesDiscovered : 0f;
}

/// <summary>Consulta paginada de pistas (filtro + orden). Ejecutada como SQL parametrizado.</summary>
public readonly record struct TrackQuery(
    string? SearchText,
    TrackField SortBy,
    SortDirection Direction,
    string? ArtistFilter,
    string? AlbumFilter,
    string? GenreFilter,
    LibraryFolderId FolderFilter,
    bool FavoritesOnly)
{
    /// <summary>
    /// Solo las pistas que están directamente en esta carpeta (ruta con «/» y terminada en «/», como la da
    /// <see cref="LibraryGroup.Path"/>). No incluye subcarpetas.
    /// </summary>
    public string? DirectoryFilter { get; init; }

    public static readonly TrackQuery All = new(null, TrackField.Title, SortDirection.Ascending, null, null, null, LibraryFolderId.None, false);
}

/// <summary>Modo del temporizador de apagado.</summary>
public enum SleepTimerMode : byte
{
    Off = 0,

    /// <summary>Pausa al cumplirse el tiempo.</summary>
    Timed = 1,

    /// <summary>Se detiene cuando acabe la canción que suena.</summary>
    EndOfTrack = 2,
}

/// <summary>Estado del temporizador de apagado (struct: se consulta cada frame).</summary>
public readonly record struct SleepTimerStatus(SleepTimerMode Mode, TimeSpan Remaining)
{
    public static readonly SleepTimerStatus Off = new(SleepTimerMode.Off, TimeSpan.Zero);

    public bool IsActive => Mode != SleepTimerMode.Off;
}
