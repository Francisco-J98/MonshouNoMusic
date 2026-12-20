using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Utils.IO;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Storage.Files;

/// <summary>
/// Borrado, movimiento y renombrado seguros de pistas:
/// <list type="bullet">
/// <item>Valida y sanea nombres (caracteres inválidos, nombres reservados de Windows, longitud).</item>
/// <item>Nunca sobrescribe: si el destino existe devuelve <see cref="ErrorCode.DestinationExists"/>.</item>
/// <item>Delega la operación física en <see cref="IPlatformFileGateway"/> (papelera en desktop,
/// MediaStore con consentimiento en Android).</item>
/// <item>Arrastra el <c>.lrc</c> asociado y actualiza la base de datos solo si la operación física tuvo éxito.</item>
/// <item>Publica <see cref="FileOperationCompletedEvent"/> y <see cref="LibraryChangedEvent"/> (diferidos).</item>
/// </list>
/// Las operaciones se serializan para evitar carreras entre peticiones concurrentes de la UI.
/// </summary>
public sealed class FileOperationService : IFileOperationService, IDisposable
{
    private readonly ILibraryRepository _repository;
    private readonly IPlatformFileGateway _gateway;
    private readonly AppEventHub _events;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileOperationService(ILibraryRepository repository, IPlatformFileGateway gateway, AppEventHub events)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(events);
        _repository = repository;
        _gateway = gateway;
        _events = events;
    }

    public async Task<FileOperationOutcome> DeleteAsync(Track track, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        var request = new FileOperationRequest(FileOperationKind.Delete, track.Id, track.Location, null);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string path = track.Location.FilePath;
            Result physical = File.Exists(path)
                ? await _gateway.DeleteAsync(track.Location, cancellationToken).ConfigureAwait(false)
                : Result.Ok; // Ya no existe: solo se limpia la base de datos.

            if (physical.IsFailure)
            {
                return Complete(request, physical, null);
            }

            if (track.LyricsFilePath is { Length: > 0 } lrc && File.Exists(lrc))
            {
                Result lyrics = await _gateway.DeleteAsync(StorageLocation.FromPath(lrc, track.Location.VolumeKind), cancellationToken).ConfigureAwait(false);
                if (lyrics.IsFailure)
                {
                    Logger.Warning(LogCategory.Storage, $"Lyrics sidecar not deleted: {lyrics.Error}");
                }
            }

            _gateway.NotifyMediaChanged(path, null);
            Result db = await _repository.RemoveTracksAsync(new[] { track.Id }, cancellationToken).ConfigureAwait(false);
            if (db.IsFailure)
            {
                Logger.Error(LogCategory.Storage, $"File deleted but DB removal failed for track {track.Id.Value}: {db.Error}");
            }

            _events.DeferredLibraryChanged.Enqueue(new LibraryChangedEvent(track.Id, LibraryChangeKind.Removed));
            return Complete(request, db, null);
        }
        catch (OperationCanceledException)
        {
            return Complete(request, Result.Fail(ErrorCode.Cancelled), null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<FileOperationOutcome> MoveAsync(Track track, string destinationDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        var request = new FileOperationRequest(FileOperationKind.Move, track.Id, track.Location, destinationDirectory);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return Complete(request, Result.Fail(ErrorCode.InvalidArgument, "destination"), null);
        }

        string fullDestination;
        try
        {
            fullDestination = Path.GetFullPath(destinationDirectory);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Complete(request, Result.Fail(ErrorCode.InvalidArgument, ex.Message), null);
        }

        string fileName = Path.GetFileName(track.Location.FilePath);
        string target = Path.Join(fullDestination, fileName);
        if (string.Equals(Path.GetDirectoryName(track.Location.FilePath), fullDestination.TrimEnd(Path.DirectorySeparatorChar), PathUtils.PathComparison))
        {
            return Complete(request, Result.Ok, track.Location);
        }

        return await RelocateAsync(request, track, target, isRename: false, fullDestination, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FileOperationOutcome> RenameAsync(Track track, string newFileNameWithoutExtension, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        var request = new FileOperationRequest(FileOperationKind.Rename, track.Id, track.Location, newFileNameWithoutExtension);
        string? sanitized = PathSanitizer.SanitizeFileName(newFileNameWithoutExtension ?? string.Empty);
        if (sanitized is null)
        {
            return Complete(request, Result.Fail(ErrorCode.InvalidFileName, newFileNameWithoutExtension), null);
        }

        string extension = Path.GetExtension(track.Location.FilePath);
        string newName = sanitized + extension;
        string directory = Path.GetDirectoryName(track.Location.FilePath) ?? string.Empty;
        string target = Path.Join(directory, newName);
        if (string.Equals(target, track.Location.FilePath, StringComparison.Ordinal))
        {
            return Complete(request, Result.Ok, track.Location);
        }

        return await RelocateAsync(request, track, target, isRename: true, newName, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FileOperationOutcome> RelocateAsync(FileOperationRequest request, Track track, string target, bool isRename, string argument, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string source = track.Location.FilePath;
            if (!File.Exists(source))
            {
                return Complete(request, Result.Fail(ErrorCode.FileNotFound, source), null);
            }

            // Renombrado que solo cambia mayúsculas en FS insensibles: el destino "existe" pero es el mismo fichero.
            // En FS sensibles (Linux) "a.mp3" y "A.mp3" pueden ser ficheros distintos: solo es el mismo
            // fichero si el directorio no contiene una entrada con el nombre exacto del destino.
            bool caseOnly = string.Equals(source, target, StringComparison.OrdinalIgnoreCase) && !DirectoryHasExactEntry(target);
            if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
            {
                return Complete(request, Result.Fail(ErrorCode.DestinationExists, target), null);
            }

            if (target.Length > 4000)
            {
                return Complete(request, Result.Fail(ErrorCode.PathTooLong, target), null);
            }

            Result<string> moved = isRename
                ? await _gateway.RenameAsync(track.Location, argument, ct).ConfigureAwait(false)
                : await _gateway.MoveAsync(track.Location, argument, ct).ConfigureAwait(false);
            if (moved.IsFailure || moved.Value is null)
            {
                return Complete(request, moved.AsResult(), null);
            }

            string newPath = moved.Value;
            string? newLyrics = await RelocateLyricsAsync(track, newPath, ct).ConfigureAwait(false);
            _gateway.NotifyMediaChanged(source, newPath);

            var newLocation = new StorageLocation(newPath, track.Location.ContentUri, track.Location.MediaStoreId, track.Location.VolumeKind);
            Result db = await _repository.UpdateLocationAsync(track.Id, newLocation, ct).ConfigureAwait(false);
            if (db.IsFailure)
            {
                Logger.Error(LogCategory.Storage, $"File relocated to {newPath} but DB update failed: {db.Error}");
            }
            else if (newLyrics is not null || track.LyricsFilePath is not null)
            {
                // La ruta de la letra se recalcula en el próximo escaneo incremental; la pista ya apunta al audio correcto.
                Logger.Debug(LogCategory.Storage, $"Lyrics sidecar relocated: {newLyrics ?? "(none)"}");
            }

            _events.DeferredLibraryChanged.Enqueue(new LibraryChangedEvent(track.Id, LibraryChangeKind.Moved));
            return Complete(request, db, newLocation);
        }
        catch (OperationCanceledException)
        {
            return Complete(request, Result.Fail(ErrorCode.Cancelled), null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> RelocateLyricsAsync(Track track, string newAudioPath, CancellationToken ct)
    {
        if (track.LyricsFilePath is not { Length: > 0 } lrc || !File.Exists(lrc))
        {
            return null;
        }

        string targetLrc = Path.ChangeExtension(newAudioPath, ".lrc");
        if (File.Exists(targetLrc))
        {
            return null;
        }

        var location = StorageLocation.FromPath(lrc, track.Location.VolumeKind);
        string? newDirectory = Path.GetDirectoryName(targetLrc);
        bool sameDirectory = string.Equals(Path.GetDirectoryName(lrc), newDirectory, PathUtils.PathComparison);
        Result<string> result = sameDirectory
            ? await _gateway.RenameAsync(location, Path.GetFileName(targetLrc), ct).ConfigureAwait(false)
            : await _gateway.MoveAsync(location, newDirectory ?? string.Empty, ct).ConfigureAwait(false);
        if (result.IsFailure)
        {
            Logger.Warning(LogCategory.Storage, $"Lyrics sidecar not relocated: {result.Error}");
            return null;
        }

        // Si se movió de carpeta conservando el nombre antiguo, se ajusta al nuevo nombre base.
        if (!sameDirectory && result.Value is { } moved && !string.Equals(moved, targetLrc, StringComparison.Ordinal))
        {
            Result<string> renamed = await _gateway.RenameAsync(StorageLocation.FromPath(moved, track.Location.VolumeKind), Path.GetFileName(targetLrc), ct).ConfigureAwait(false);
            return renamed.IsSuccess ? renamed.Value : moved;
        }

        return result.Value;
    }

    private static bool DirectoryHasExactEntry(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        string name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (string.Equals(Path.GetFileName(entry), name, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return File.Exists(path);
        }

        return false;
    }

    private FileOperationOutcome Complete(FileOperationRequest request, Result result, StorageLocation? newLocation)
    {
        if (result.IsFailure && result.Error != ErrorCode.Cancelled)
        {
            Logger.Warning(LogCategory.Storage, $"{request.Kind} failed for {request.Source.FilePath}: {result.Error} {result.Detail}");
        }

        _events.DeferredFileOperations.Enqueue(new FileOperationCompletedEvent(request.Kind, request.TrackId, result.Error));
        return new FileOperationOutcome(request, result, newLocation);
    }

    public void Dispose() => _gate.Dispose();
}
