using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Storage;

/// <summary>
/// Operaciones físicas seguras sobre ficheros de música (borrar, mover, renombrar), coordinadas
/// con la base de datos y con los permisos de plataforma (Scoped Storage en Android 11+).
/// La UI DEBE pedir confirmación al usuario antes de <see cref="DeleteAsync"/>.
/// </summary>
public interface IFileOperationService
{
    Task<FileOperationOutcome> DeleteAsync(Track track, CancellationToken cancellationToken);

    Task<FileOperationOutcome> MoveAsync(Track track, string destinationDirectory, CancellationToken cancellationToken);

    /// <summary>Renombra conservando la extensión; el nombre se sanea antes de aplicarse.</summary>
    Task<FileOperationOutcome> RenameAsync(Track track, string newFileNameWithoutExtension, CancellationToken cancellationToken);
}
