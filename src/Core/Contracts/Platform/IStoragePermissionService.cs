using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Platform;

/// <summary>
/// Permisos de almacenamiento. Android 13+: <c>READ_MEDIA_AUDIO</c>; Android 11–12:
/// <c>READ_EXTERNAL_STORAGE</c>; escritura/borrado de ficheros ajenos vía
/// <c>MediaStore.createWriteRequest</c>/<c>createDeleteRequest</c> (consentimiento por lote).
/// Desktop: siempre concedido salvo errores de ACL del SO.
/// </summary>
public interface IStoragePermissionService
{
    PermissionStatus GetAudioReadStatus();

    Task<PermissionStatus> RequestAudioReadAsync(CancellationToken cancellationToken);

    /// <summary>Indica si la ruta puede modificarse directamente sin consentimiento adicional.</summary>
    bool CanModifyDirectly(in StorageLocation location);

    /// <summary>Solicita consentimiento del usuario para modificar/borrar un lote de elementos.</summary>
    Task<Result> RequestModificationConsentAsync(IReadOnlyList<StorageLocation> locations, bool forDelete, CancellationToken cancellationToken);
}
