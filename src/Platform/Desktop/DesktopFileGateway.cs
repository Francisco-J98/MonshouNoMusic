using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Platform.Desktop;

/// <summary>
/// Operaciones físicas en Windows/Linux/macOS. El borrado usa la papelera del sistema
/// (<see cref="OS.MoveToTrash"/>, ejecutado en el hilo principal) para que sea recuperable; si la
/// papelera no está disponible (p. ej. unidad de red) se informa del error en lugar de borrar
/// definitivamente, salvo que <see cref="AllowPermanentDeleteFallback"/> esté activo.
/// Mover entre volúmenes funciona porque <see cref="File.Move(string, string, bool)"/> copia y borra.
/// </summary>
public sealed class DesktopFileGateway(IMainThreadDispatcher dispatcher) : IPlatformFileGateway
{
    private readonly IMainThreadDispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

    public bool AllowPermanentDeleteFallback { get; set; }

    public async Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken)
    {
        string path = location.FilePath;
        if (!File.Exists(path))
        {
            return Result.Ok;
        }

        Error trash = await RunOnMainThreadAsync(path, cancellationToken).ConfigureAwait(false);
        if (trash == Error.Ok && !File.Exists(path))
        {
            return Result.Ok;
        }

        if (!AllowPermanentDeleteFallback)
        {
            return Result.Fail(ErrorCode.IoError, "trash unavailable: " + trash.ToString());
        }

        try
        {
            File.Delete(path);
            return Result.Ok;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result.Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }

    public Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken)
    {
        // Defensa en profundidad: solo un nombre de fichero, nunca una ruta (evita "../" hacia otra carpeta).
        if (string.IsNullOrWhiteSpace(newFileName) || !string.Equals(Path.GetFileName(newFileName), newFileName, StringComparison.Ordinal) || newFileName is "." or "..")
        {
            return Task.FromResult(Result<string>.Fail(ErrorCode.InvalidFileName, newFileName));
        }

        string directory = Path.GetDirectoryName(location.FilePath) ?? string.Empty;
        return Task.FromResult(MoveFile(location.FilePath, Path.Join(directory, newFileName)));
    }

    public Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(destinationDirectory);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Task.FromResult(Result<string>.Fail(AtomicFile.MapException(ex), ex.Message));
        }

        return Task.FromResult(MoveFile(location.FilePath, Path.Join(destinationDirectory, Path.GetFileName(location.FilePath))));
    }

    public bool CanReplaceInPlace(in StorageLocation location) => true;

    /// <summary>Copia el fichero preparado junto al destino y lo confirma con <c>File.Replace</c>.</summary>
    public Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken) =>
        Task.Run(() => AtomicFile.ReplaceWithCopyOf(location.FilePath, preparedFilePath, cancellationToken), cancellationToken);

    public void NotifyMediaChanged(string oldPath, string? newPath)
    {
        // Desktop no tiene un indexador multimedia central que notificar.
    }

    private static Result<string> MoveFile(string source, string target)
    {
        try
        {
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase) && !string.Equals(source, target, StringComparison.Ordinal))
            {
                // Cambio solo de mayúsculas en FS insensibles: paso intermedio para que el SO lo aplique.
                string temp = source + ".mp-rename";
                File.Move(source, temp, overwrite: false);
                try
                {
                    File.Move(temp, target, overwrite: false);
                }
                catch (Exception ex) when (AtomicFile.IsIoException(ex))
                {
                    // Destino ocupado por otro fichero (FS sensible a mayúsculas): se deshace el paso intermedio.
                    File.Move(temp, source, overwrite: false);
                    throw;
                }
            }
            else
            {
                File.Move(source, target, overwrite: false);
            }

            return Result<string>.Ok(target);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            ErrorCode code = File.Exists(target) ? ErrorCode.DestinationExists : AtomicFile.MapException(ex);
            return Result<string>.Fail(code, ex.Message);
        }
    }

    private Task<Error> RunOnMainThreadAsync(string path, CancellationToken cancellationToken)
    {
        if (_dispatcher.IsMainThread)
        {
            return Task.FromResult(OS.MoveToTrash(path));
        }

        var tcs = new TaskCompletionSource<Error>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = cancellationToken.Register(static state => ((TaskCompletionSource<Error>)state!).TrySetCanceled(), tcs);
        _dispatcher.Post(static state =>
        {
            (string p, TaskCompletionSource<Error> t, CancellationTokenRegistration r) = state;
            r.Dispose();
            if (!t.Task.IsCompleted)
            {
                t.TrySetResult(OS.MoveToTrash(p));
            }
        }, (path, tcs, registration));
        return tcs.Task;
    }
}
