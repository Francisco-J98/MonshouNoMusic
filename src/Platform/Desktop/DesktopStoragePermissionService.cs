using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Platform.Desktop;

/// <summary>
/// En desktop no hay permisos de ejecución por app: el acceso lo deciden las ACL del sistema de
/// ficheros y los errores concretos se reportan en cada operación (<see cref="ErrorCode.AccessDenied"/>).
/// </summary>
public sealed class DesktopStoragePermissionService : IStoragePermissionService
{
    public PermissionStatus GetAudioReadStatus() => PermissionStatus.Granted;

    public Task<PermissionStatus> RequestAudioReadAsync(CancellationToken cancellationToken) => Task.FromResult(PermissionStatus.Granted);

    public bool CanModifyDirectly(in StorageLocation location) => true;

    public Task<Result> RequestModificationConsentAsync(IReadOnlyList<StorageLocation> locations, bool forDelete, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Ok);
}
