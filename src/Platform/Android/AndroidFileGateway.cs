using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Platform.Abstractions;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Operaciones físicas en Android con Scoped Storage:
/// <list type="number">
/// <item>Si el permiso lo permite (API ≤ 28 o fichero propio), operación directa con <see cref="File"/>
/// y notificación al MediaScanner.</item>
/// <item>Si no, MediaStore: <c>ContentResolver.delete/update</c>. Si el fichero pertenece a otra app, el
/// plugin lanza el diálogo del sistema (API 30+: <c>createDeleteRequest</c>/<c>createWriteRequest</c>;
/// API 29: <c>RecoverableSecurityException.userAction</c>) y se reintenta tras la aceptación.</item>
/// </list>
/// Mover: MediaStore solo permite destinos dentro de las colecciones estándar del mismo volumen
/// (Music/, Podcasts/, Audiobooks/, Ringtones/, Alarms/, Notifications/, Recordings/).
/// </summary>
public sealed class AndroidFileGateway(AndroidPluginBridge plugin, IStoragePermissionService permissions) : IPlatformFileGateway
{
    private const int MaxAttempts = 2;
    private readonly AndroidPluginBridge _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
    private readonly IStoragePermissionService _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));

    public async Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken)
    {
        if (_permissions.CanModifyDirectly(location))
        {
            Result direct = TryDirect(() => File.Delete(location.FilePath));
            if (direct.IsSuccess)
            {
                return direct;
            }
        }

        string? uri = ResolveUri(location);
        if (uri is null)
        {
            return File.Exists(location.FilePath) ? Result.Fail(ErrorCode.AccessDenied, "not in MediaStore") : Result.Ok;
        }

        int status = await RunWithConsentAsync(id => _plugin.DeleteMedia(uri, id), cancellationToken).ConfigureAwait(false);
        // API 30+: al aceptar createDeleteRequest el sistema ya borró el fichero (el reintento devuelve NotFound).
        return status is AndroidPluginContract.MediaOpStatus.Ok or AndroidPluginContract.MediaOpStatus.NotFound
            ? Result.Ok
            : MapStatus(status);
    }

    public async Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(location.FilePath) ?? string.Empty;
        string target = Path.Join(directory, newFileName);
        if (_permissions.CanModifyDirectly(location))
        {
            Result direct = TryDirect(() => File.Move(location.FilePath, target, overwrite: false));
            if (direct.IsSuccess)
            {
                NotifyMediaChanged(location.FilePath, target);
                return Result<string>.Ok(target);
            }
        }

        string? uri = ResolveUri(location);
        if (uri is null)
        {
            return Result<string>.Fail(ErrorCode.AccessDenied, "not in MediaStore");
        }

        int status = await RunWithConsentAsync(id => _plugin.RenameMedia(uri, newFileName, id), cancellationToken).ConfigureAwait(false);
        return status == AndroidPluginContract.MediaOpStatus.Ok
            ? Result<string>.Ok(ResolveNewPath(uri, target))
            : Result<string>.Fail(MapStatus(status).Error, uri);
    }

    public async Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken)
    {
        string target = Path.Join(destinationDirectory, Path.GetFileName(location.FilePath));
        if (_permissions.CanModifyDirectly(location))
        {
            Result direct = TryDirect(() =>
            {
                Directory.CreateDirectory(destinationDirectory);
                File.Move(location.FilePath, target, overwrite: false);
            });
            if (direct.IsSuccess)
            {
                NotifyMediaChanged(location.FilePath, target);
                return Result<string>.Ok(target);
            }
        }

        string? uri = ResolveUri(location);
        if (uri is null)
        {
            return Result<string>.Fail(ErrorCode.AccessDenied, "not in MediaStore");
        }

        int status = await RunWithConsentAsync(id => _plugin.MoveMedia(uri, destinationDirectory, id), cancellationToken).ConfigureAwait(false);
        return status == AndroidPluginContract.MediaOpStatus.Ok
            ? Result<string>.Ok(ResolveNewPath(uri, target))
            : Result<string>.Fail(MapStatus(status).Error, destinationDirectory);
    }

    public bool CanReplaceInPlace(in StorageLocation location) => _permissions.CanModifyDirectly(location);

    public async Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken)
    {
        if (_permissions.CanModifyDirectly(location))
        {
            Result direct = await Task.Run(() => AtomicFile.ReplaceWithCopyOf(location.FilePath, preparedFilePath, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (direct.IsSuccess)
            {
                NotifyMediaChanged(location.FilePath, null);
                return direct;
            }
        }

        string? uri = ResolveUri(location);
        if (uri is null)
        {
            return Result.Fail(ErrorCode.AccessDenied, "not in MediaStore");
        }

        // La copia (posiblemente de cientos de MB) se ejecuta en un hilo de fondo, nunca en el principal.
        int status = await Task.Run(
            () => RunWithConsentAsync(id => _plugin.OverwriteMedia(uri, preparedFilePath, id), cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return MapStatus(status);
    }

    public void NotifyMediaChanged(string oldPath, string? newPath) =>
        _plugin.ScanFiles(newPath is null ? [oldPath] : [oldPath, newPath]);

    private string? ResolveUri(StorageLocation location)
    {
        if (location.HasMediaStoreIdentity)
        {
            return location.ContentUri;
        }

        (long id, string? uri) = _plugin.FindMediaStoreEntry(location.FilePath);
        return id > 0 ? uri : null;
    }

    private string ResolveNewPath(string uri, string expected)
    {
        string actual = _plugin.GetMediaPath(uri);
        return string.IsNullOrEmpty(actual) ? expected : actual;
    }

    /// <summary>Ejecuta la operación; si el plugin lanzó el diálogo del sistema, espera la respuesta y reintenta.</summary>
    private async Task<int> RunWithConsentAsync(Func<int, int> operation, CancellationToken cancellationToken)
    {
        int status = AndroidPluginContract.MediaOpStatus.Failed;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            int requestId = _plugin.NextRequestId();
            Task<bool> consent = _plugin.RegisterConsent(requestId, cancellationToken);
            status = operation(requestId);
            if (status != AndroidPluginContract.MediaOpStatus.ConsentLaunched)
            {
                _plugin.CancelConsent(requestId);
                return status;
            }

            if (!await consent.ConfigureAwait(false))
            {
                return -1;
            }
        }

        return status;
    }

    private static Result MapStatus(int status) => status switch
    {
        AndroidPluginContract.MediaOpStatus.Ok => Result.Ok,
        -1 => Result.Fail(ErrorCode.UserConsentDenied),
        AndroidPluginContract.MediaOpStatus.ConsentLaunched => Result.Fail(ErrorCode.UserConsentRequired),
        AndroidPluginContract.MediaOpStatus.InvalidDestination => Result.Fail(ErrorCode.InvalidArgument, "destination outside MediaStore collections"),
        AndroidPluginContract.MediaOpStatus.NotFound => Result.Fail(ErrorCode.FileNotFound),
        AndroidPluginContract.MediaOpStatus.DestinationExists => Result.Fail(ErrorCode.DestinationExists),
        _ => Result.Fail(ErrorCode.IoError, "MediaStore operation failed"),
    };

    private static Result TryDirect(Action action)
    {
        try
        {
            action();
            return Result.Ok;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result.Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }
}
