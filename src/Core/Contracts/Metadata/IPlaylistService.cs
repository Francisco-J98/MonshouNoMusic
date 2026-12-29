using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Metadata;

/// <summary>
/// Repositorio de playlists manuales e inteligentes. Las posiciones son índices 0..N-1 en el orden
/// visible; la implementación las mantiene compactas aunque se borren pistas de la biblioteca.
/// </summary>
public interface IPlaylistRepository
{
    ValueTask<IReadOnlyList<Playlist>> GetAllAsync(CancellationToken cancellationToken);

    ValueTask<Playlist?> GetAsync(PlaylistId id, CancellationToken cancellationToken);

    ValueTask<Result<Playlist>> CreateAsync(string name, PlaylistKind kind, SmartPlaylistDefinition? definition, CancellationToken cancellationToken);

    ValueTask<Result> RenameAsync(PlaylistId id, string newName, CancellationToken cancellationToken);

    ValueTask<Result> DeleteAsync(PlaylistId id, CancellationToken cancellationToken);

    ValueTask<Result> UpdateSmartDefinitionAsync(PlaylistId id, SmartPlaylistDefinition definition, CancellationToken cancellationToken);

    /// <summary>Número de pistas (manual: guardadas; inteligente: resultado actual de las reglas).</summary>
    ValueTask<int> CountTracksAsync(PlaylistId id, CancellationToken cancellationToken);

    /// <summary>Resuelve las pistas (manual: orden guardado; inteligente: evalúa reglas) en un buffer del llamador.</summary>
    ValueTask<int> GetTrackIdsAsync(PlaylistId id, int offset, Memory<TrackId> destination, CancellationToken cancellationToken);

    /// <summary>Inserta en <paramref name="insertIndex"/> (fuera de rango = al final). Solo playlists manuales.</summary>
    ValueTask<Result> AddTracksAsync(PlaylistId id, ReadOnlyMemory<TrackId> tracks, int insertIndex, CancellationToken cancellationToken);

    /// <summary>Sustituye todo el contenido (guardar cola, importar .m3u8).</summary>
    ValueTask<Result> ReplaceTracksAsync(PlaylistId id, ReadOnlyMemory<TrackId> tracks, CancellationToken cancellationToken);

    ValueTask<Result> RemoveTracksAtAsync(PlaylistId id, ReadOnlyMemory<int> positions, CancellationToken cancellationToken);

    ValueTask<Result> MoveTrackAsync(PlaylistId id, int fromIndex, int toIndex, CancellationToken cancellationToken);
}

/// <summary>Resultado de importar una playlist: entradas resueltas y las que no se encontraron.</summary>
public sealed record PlaylistImportResult(Playlist Playlist, int TotalEntries, int MatchedEntries, IReadOnlyList<string> MissingEntries);

/// <summary>Importación/exportación <c>.m3u8</c> / <c>.m3u</c> (UTF-8, rutas relativas cuando es posible).</summary>
public interface IPlaylistInterop
{
    /// <summary>Importa creando una playlist manual. <paramref name="name"/> nulo = <c>#PLAYLIST</c> o nombre del fichero.</summary>
    Task<Result<PlaylistImportResult>> ImportM3u8Async(string filePath, string? name, CancellationToken cancellationToken);

    /// <summary>Exporta (manual o inteligente) de forma atómica. Devuelve el número de entradas escritas.</summary>
    Task<Result<int>> ExportM3u8Async(PlaylistId id, string destinationPath, bool relativePaths, CancellationToken cancellationToken);
}

/// <summary>Letras sincronizadas <c>.lrc</c> (con respaldo en la letra embebida sin sincronizar).</summary>
public interface ILyricsProvider
{
    /// <summary>Carga y parsea la letra; las líneas quedan ordenadas por tiempo.</summary>
    ValueTask<Result<LyricsDocument>> LoadAsync(Track track, CancellationToken cancellationToken);

    /// <summary>Guarda como <c>.lrc</c> junto al audio (o en datos de la app si no es escribible). Devuelve la ruta final.</summary>
    Task<Result<string>> SaveAsync(Track track, LyricsDocument lyrics, CancellationToken cancellationToken);

    /// <summary>Elimina la <c>.lrc</c> asociada.</summary>
    Task<Result> DeleteAsync(Track track, CancellationToken cancellationToken);

    /// <summary>Interpreta el texto del editor: LRC con marcas de tiempo o letra sin sincronizar.</summary>
    LyricsDocument Parse(string text);

    /// <summary>Texto LRC editable de una letra (inverso de <see cref="Parse"/>).</summary>
    string Serialize(LyricsDocument lyrics);
}

/// <summary>Línea de letra sincronizada.</summary>
public readonly record struct LyricsLine(double TimeSeconds, string Text);

/// <summary>Origen de una letra cargada.</summary>
public enum LyricsSource : byte
{
    None = 0,
    LrcFile = 1,
    Embedded = 2,
}

/// <summary>Documento de letra (sincronizada o no). Las líneas ya incluyen el <c>[offset:]</c>.</summary>
public sealed record LyricsDocument(IReadOnlyList<LyricsLine> Lines, bool IsSynchronized)
{
    public static readonly LyricsDocument Empty = new([], false);

    public LyricsSource Source { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Artist { get; init; } = string.Empty;

    public string Album { get; init; } = string.Empty;

    /// <summary>Ruta del fichero .lrc de origen (vacía si es embebida).</summary>
    public string FilePath { get; init; } = string.Empty;

    public bool IsEmpty => Lines.Count == 0;

    /// <summary>Índice de la línea activa por búsqueda binaria (Zero-GC).</summary>
    public int FindLineIndex(double positionSeconds)
    {
        int lo = 0;
        int hi = Lines.Count - 1;
        int result = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (Lines[mid].TimeSeconds <= positionSeconds)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return result;
    }
}
