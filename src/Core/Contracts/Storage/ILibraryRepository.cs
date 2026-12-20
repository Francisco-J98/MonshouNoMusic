using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Storage;

/// <summary>
/// Repositorio de biblioteca (SQLite WAL, Fase 2). Las consultas son paginadas para que la lista
/// virtualizada solo materialice las filas visibles.
/// </summary>
public interface ILibraryRepository : IAsyncDisposable
{
    /// <summary>Abre/crea la base de datos y aplica migraciones.</summary>
    ValueTask<Result> InitializeAsync(CancellationToken cancellationToken);

    ValueTask<int> CountTracksAsync(TrackQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Obtiene los ids de una página de resultados, escribiéndolos en <paramref name="destination"/>
    /// (buffer reutilizable del llamador) para no asignar listas.
    /// </summary>
    /// <returns>Número de ids escritos.</returns>
    ValueTask<int> QueryTrackIdsAsync(TrackQuery query, int offset, Memory<TrackId> destination, CancellationToken cancellationToken);

    ValueTask<Track?> GetTrackAsync(TrackId id, CancellationToken cancellationToken);

    /// <summary>Carga varias pistas por id rellenando <paramref name="destination"/> en el mismo orden.</summary>
    ValueTask<int> GetTracksAsync(ReadOnlyMemory<TrackId> ids, Memory<Track?> destination, CancellationToken cancellationToken);

    ValueTask<Track?> FindByPathAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>Pistas cuyo nombre de fichero coincide (sin distinguir mayúsculas). Para importar playlists de otro equipo.</summary>
    ValueTask<IReadOnlyList<Track>> FindByFileNameAsync(string fileName, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Fase 4: agrupa la biblioteca por álbum, artista o género (con búsqueda FTS opcional sobre las
    /// pistas). Orden alfabético; pensado para cargarse una vez por vista (no es hot-path).
    /// </summary>
    ValueTask<IReadOnlyList<LibraryGroup>> GetGroupsAsync(LibraryGroupKind kind, string? searchText, CancellationToken cancellationToken);

    /// <summary>Inserta o actualiza en lote dentro de una transacción.</summary>
    ValueTask<Result> UpsertTracksAsync(IReadOnlyList<Track> tracks, CancellationToken cancellationToken);

    /// <summary>Firmas (tamaño + mtime) de todas las pistas para el escaneo incremental.</summary>
    ValueTask<IReadOnlyDictionary<string, FileSignature>> GetFileSignaturesAsync(CancellationToken cancellationToken);

    ValueTask<Result> UpdateLocationAsync(TrackId id, StorageLocation newLocation, CancellationToken cancellationToken);

    ValueTask<Result> UpdateStatsAsync(TrackId id, TrackStats stats, CancellationToken cancellationToken);

    ValueTask<Result> RemoveTracksAsync(ReadOnlyMemory<TrackId> ids, CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<LibraryFolder>> GetFoldersAsync(CancellationToken cancellationToken);

    ValueTask<Result<LibraryFolder>> AddFolderAsync(string path, StorageVolumeKind kind, bool recursive, CancellationToken cancellationToken);

    ValueTask<Result> RemoveFolderAsync(LibraryFolderId id, bool removeTracks, CancellationToken cancellationToken);

    ValueTask<Result> SetFolderEnabledAsync(LibraryFolderId id, bool enabled, CancellationToken cancellationToken);

    ValueTask<Result> MarkFolderScannedAsync(LibraryFolderId id, DateTime scannedUtc, CancellationToken cancellationToken);
}
