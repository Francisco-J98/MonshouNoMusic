using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Utils.IO;

/// <summary>
/// Escritura atómica: se escribe un fichero temporal en el MISMO directorio, se fuerza a disco
/// (<see cref="FileStream.Flush(bool)"/>) y se reemplaza el original con <see cref="File.Replace(string, string, string?)"/>.
/// Si el proceso muere a mitad, el original permanece intacto. Si el sistema de ficheros no
/// soporta <c>Replace</c> (algunos FAT/exFAT/SAF), se usa <see cref="File.Move(string, string, bool)"/> con sobrescritura.
/// </summary>
public static class AtomicFile
{
    private const string TempSuffix = ".mp-tmp";
    private const string BackupSuffix = ".mp-bak";

    /// <summary>Delegado que escribe el contenido completo en el stream temporal.</summary>
    public delegate ValueTask ContentWriter<in TState>(Stream destination, TState state, CancellationToken cancellationToken);

    /// <summary>Escribe <paramref name="content"/> de forma atómica en <paramref name="path"/>.</summary>
    public static Result WriteAllBytes(string path, ReadOnlySpan<byte> content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string tempPath = BuildTempPath(path);
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            {
                fs.Write(content);
                fs.Flush(flushToDisk: true);
            }

            return Commit(tempPath, path);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            TryDelete(tempPath);
            return Result.Fail(MapException(ex), ex.Message);
        }
    }

    /// <summary>
    /// Escribe de forma atómica mediante un delegado (p. ej. reescritura de tags que copia el audio
    /// original al temporal). El estado se pasa explícitamente para evitar closures.
    /// </summary>
    public static async Task<Result> WriteAsync<TState>(string path, TState state, ContentWriter<TState> writer, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(writer);
        string tempPath = BuildTempPath(path);
        try
        {
            await using (var fs = new FileStream(tempPath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 64 * 1024,
                Options = FileOptions.Asynchronous,
            }))
            {
                await writer(fs, state, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            return Commit(tempPath, path);
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            return Result.Fail(ErrorCode.Cancelled);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            TryDelete(tempPath);
            return Result.Fail(MapException(ex), ex.Message);
        }
    }

    /// <summary>Ruta de temporal oculto en el mismo directorio que <paramref name="path"/> (requisito de <c>File.Replace</c>).</summary>
    public static string CreateTempPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return BuildTempPath(path);
    }

    /// <summary>
    /// Confirma un temporal ya escrito y verificado sobre <paramref name="path"/> (reemplazo atómico).
    /// Si falla, el temporal se elimina y el original queda intacto.
    /// </summary>
    public static Result CommitTemp(string tempPath, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            return Commit(tempPath, path);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            TryDelete(tempPath);
            return Result.Fail(MapException(ex), ex.Message);
        }
    }

    /// <summary>Reemplaza atómicamente <paramref name="targetPath"/> con una copia de <paramref name="preparedFilePath"/> (que puede estar en otro volumen).</summary>
    public static Result ReplaceWithCopyOf(string targetPath, string preparedFilePath, CancellationToken cancellationToken)
    {
        string temp = CreateTempPath(targetPath);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(preparedFilePath, temp, overwrite: false);
            return CommitTemp(temp, targetPath);
        }
        catch (OperationCanceledException)
        {
            return Result.Fail(ErrorCode.Cancelled);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            return Result.Fail(MapException(ex), ex.Message);
        }
        finally
        {
            DeleteQuietly(temp);
        }
    }

    /// <summary>Borrado de mejor esfuerzo (no lanza).</summary>
    public static bool DeleteQuietly(string path) => TryDelete(path);

    /// <summary>Elimina temporales huérfanos de una ejecución interrumpida en <paramref name="directory"/>.</summary>
    public static int CleanupOrphans(string directory)
    {
        int removed = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*" + TempSuffix))
            {
                if (TryDelete(file))
                {
                    removed++;
                }
            }
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            // Directorio inaccesible: nada que limpiar.
        }

        return removed;
    }

    /// <summary>Traduce excepciones de E/S a <see cref="ErrorCode"/>.</summary>
    public static ErrorCode MapException(Exception ex) => ex switch
    {
        FileNotFoundException => ErrorCode.FileNotFound,
        DirectoryNotFoundException => ErrorCode.DirectoryNotFound,
        UnauthorizedAccessException => ErrorCode.AccessDenied,
        PathTooLongException => ErrorCode.PathTooLong,
        OperationCanceledException => ErrorCode.Cancelled,
        IOException io when IsDiskFull(io) => ErrorCode.DiskFull,
        IOException io when IsSharingViolation(io) => ErrorCode.FileInUse,
        IOException => ErrorCode.IoError,
        ArgumentException => ErrorCode.InvalidArgument,
        NotSupportedException => ErrorCode.NotSupported,
        _ => ErrorCode.Unknown,
    };

    public static bool IsIoException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static Result Commit(string tempPath, string path)
    {
        if (!File.Exists(path))
        {
            File.Move(tempPath, path, overwrite: false);
            return Result.Ok;
        }

        string backupPath = path + BackupSuffix;
        try
        {
            File.Replace(tempPath, path, backupPath, ignoreMetadataErrors: true);
            TryDelete(backupPath);
            return Result.Ok;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException)
        {
            // Si Replace llegó a mover el original a la copia de seguridad, restaurarlo primero.
            if (!File.Exists(path) && File.Exists(backupPath))
            {
                File.Move(backupPath, path);
            }

            // Fallback: rename con sobrescritura (atómico en POSIX; casi atómico en NTFS).
            File.Move(tempPath, path, overwrite: true);
            TryDelete(backupPath);
            return Result.Ok;
        }
    }

    private static string BuildTempPath(string path)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new ArgumentException("Ruta sin directorio.", nameof(path));
        string name = Path.GetFileName(path);
        return Path.Combine(directory, "." + name + "." + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + Environment.TickCount64.ToString(System.Globalization.CultureInfo.InvariantCulture) + TempSuffix);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            // Ignorado: limpieza de mejor esfuerzo.
        }

        return false;
    }

    private static bool IsDiskFull(IOException ex)
    {
        const int ErrorHandleDiskFull = unchecked((int)0x80070027);
        const int ErrorDiskFull = unchecked((int)0x80070070);
        const int Enospc = 28;
        return ex.HResult is ErrorHandleDiskFull or ErrorDiskFull or Enospc;
    }

    private static bool IsSharingViolation(IOException ex)
    {
        const int ErrorSharingViolation = unchecked((int)0x80070020);
        const int ErrorLockViolation = unchecked((int)0x80070021);
        return ex.HResult is ErrorSharingViolation or ErrorLockViolation;
    }
}
