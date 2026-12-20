using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>Identificador fuerte de pista (clave primaria SQLite).</summary>
public readonly record struct TrackId(long Value) : IComparable<TrackId>
{
    public static readonly TrackId None = new(0);

    public bool IsValid => Value > 0;

    public int CompareTo(TrackId other) => Value.CompareTo(other.Value);

    public static bool operator <(TrackId left, TrackId right) => left.Value < right.Value;

    public static bool operator <=(TrackId left, TrackId right) => left.Value <= right.Value;

    public static bool operator >(TrackId left, TrackId right) => left.Value > right.Value;

    public static bool operator >=(TrackId left, TrackId right) => left.Value >= right.Value;
}

/// <summary>Identificador fuerte de playlist.</summary>
public readonly record struct PlaylistId(long Value)
{
    public static readonly PlaylistId None = new(0);

    public bool IsValid => Value > 0;
}

/// <summary>Identificador fuerte de carpeta monitorizada.</summary>
public readonly record struct LibraryFolderId(long Value)
{
    public static readonly LibraryFolderId None = new(0);

    public bool IsValid => Value > 0;
}

/// <summary>Hash de contenido de carátula (clave de caché LRU y de ficheros en disco).</summary>
public readonly record struct ArtworkKey(ulong Hash)
{
    public static readonly ArtworkKey None = new(0);

    public bool IsValid => Hash != 0;
}
