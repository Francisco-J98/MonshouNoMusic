using System;
using System.IO;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Utils.IO;

/// <summary>Información básica de un fichero obtenida sin lanzar excepciones.</summary>
public readonly record struct FileProbeInfo(long Length, DateTime LastWriteUtc, bool IsReadOnly);

/// <summary>
/// Sondeo defensivo de ficheros: existencia, tamaño, permisos y lectura de cabecera, mapeando
/// cualquier fallo a <see cref="ErrorCode"/> (SD extraída, permisos revocados, ficheros truncados).
/// </summary>
public static class SafeFileProbe
{
    /// <summary>Tamaño mínimo plausible de un fichero de audio.</summary>
    public const long MinimumAudioFileLength = 128;

    public static Result<FileProbeInfo> Probe(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return Result<FileProbeInfo>.Fail(ErrorCode.FileNotFound, path);
            }

            if (info.Length < MinimumAudioFileLength)
            {
                return Result<FileProbeInfo>.Fail(ErrorCode.TruncatedFile, path);
            }

            return Result<FileProbeInfo>.Ok(new FileProbeInfo(info.Length, info.LastWriteTimeUtc, info.IsReadOnly));
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<FileProbeInfo>.Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }

    /// <summary>Lee hasta <c>destination.Length</c> bytes desde <paramref name="offset"/>.</summary>
    public static Result<int> TryReadBytes(string path, long offset, Span<byte> destination)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int total = 0;
            while (total < destination.Length)
            {
                int read = RandomAccess.Read(handle, destination[total..], offset + total);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return Result<int>.Ok(total);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<int>.Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }

    /// <summary>Comprueba si se puede escribir en un directorio creando y borrando un fichero de prueba.</summary>
    public static bool IsDirectoryWritable(string directory)
    {
        string probe = Path.Combine(directory, ".mp-write-probe-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return false;
        }
    }
}
