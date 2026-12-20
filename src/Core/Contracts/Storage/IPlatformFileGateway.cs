using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Storage;

/// <summary>
/// Operación física de bajo nivel dependiente de plataforma. Desktop: <c>File.Move</c> y papelera del
/// sistema. Android 10+: intento directo y, si el fichero no pertenece a la app, <c>MediaStore</c> con
/// diálogo de consentimiento del sistema (<c>createWriteRequest</c>/<c>createDeleteRequest</c> o
/// <c>RecoverableSecurityException</c>). Las validaciones, la base de datos y los eventos los gestiona
/// <see cref="IFileOperationService"/>.
/// </summary>
public interface IPlatformFileGateway
{
    /// <summary>Elimina el fichero (a la papelera cuando la plataforma lo permite).</summary>
    Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken);

    /// <summary>Renombra; <paramref name="newFileName"/> ya viene saneado e incluye la extensión. Devuelve la nueva ruta.</summary>
    Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken);

    /// <summary>Mueve a otro directorio conservando el nombre. Devuelve la nueva ruta.</summary>
    Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken);

    /// <summary>
    /// <c>true</c> si la app puede crear un temporal en el directorio del fichero y reemplazarlo con
    /// <c>File.Replace</c> (desktop; Android ≤ 9 o ficheros propios). Si es <c>false</c>, la reescritura
    /// se prepara en caché y se confirma con <see cref="OverwriteContentAsync"/>.
    /// </summary>
    bool CanReplaceInPlace(in StorageLocation location);

    /// <summary>
    /// Sustituye el contenido de <paramref name="location"/> por el de <paramref name="preparedFilePath"/>
    /// (fichero completo ya verificado). Android 10+: <c>ContentResolver.openFileDescriptor("rwt")</c>
    /// con consentimiento <c>createWriteRequest</c> si el fichero pertenece a otra app.
    /// </summary>
    Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken);

    /// <summary>Informa al indexador del sistema (MediaScanner) de rutas cambiadas. No-op en desktop.</summary>
    void NotifyMediaChanged(string oldPath, string? newPath);
}
