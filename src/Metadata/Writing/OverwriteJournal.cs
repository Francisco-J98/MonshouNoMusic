using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Sobrescritura protegida para Scoped Storage, donde no existe <c>File.Replace</c> sobre ficheros de
/// otras apps: el contenido se reescribe in situ vía <c>ContentResolver</c>. Para que una interrupción
/// (batería, cierre forzado) no deje la pista corrupta:
/// <list type="number">
/// <item>se copia el original a la caché (<c>.bak</c>) y se escribe un diario (<c>.journal</c>);</item>
/// <item>se sobrescribe y se verifica tamaño + relectura;</item>
/// <item>si falla, se restaura desde la copia; al arrancar, <see cref="RecoverAsync"/> completa
/// cualquier restauración pendiente.</item>
/// </list>
/// </summary>
internal static class OverwriteJournal
{
    private const string JournalExtension = ".journal";
    private const string BackupExtension = ".bak";

    public static async Task<Result> OverwriteWithBackupAsync(
        string scratchDirectory,
        IPlatformFileGateway gateway,
        IMetadataReader verifier,
        StorageLocation target,
        string preparedPath,
        CancellationToken ct)
    {
        Directory.CreateDirectory(scratchDirectory);
        string id = Guid.NewGuid().ToString("N");
        string backup = Path.Join(scratchDirectory, id + BackupExtension);
        string journal = Path.Join(scratchDirectory, id + JournalExtension);
        long newLength = new FileInfo(preparedPath).Length;
        long originalLength = -1;
        bool journaled = false;
        try
        {
            File.Copy(target.FilePath, backup, overwrite: false);
            originalLength = new FileInfo(backup).Length;
            WriteJournal(journal, target, backup, newLength, originalLength);
            journaled = true;

            Result written = await gateway.OverwriteContentAsync(target, preparedPath, ct).ConfigureAwait(false);
            if (written.IsFailure)
            {
                // El consentimiento denegado o un fallo antes de escribir no tocan el original; si llegó a
                // truncarse, se restaura.
                if (!LooksIntact(target.FilePath, originalLength, verifier))
                {
                    await RestoreAsync(gateway, target, backup).ConfigureAwait(false);
                }

                return written;
            }

            if (!LooksIntact(target.FilePath, newLength, verifier))
            {
                Logger.Error(LogCategory.Metadata, $"Sobrescritura MediaStore no verificada; restaurando {target.FilePath}");
                Result restored = await RestoreAsync(gateway, target, backup).ConfigureAwait(false);
                return Result.Fail(ErrorCode.MetadataWriteFailed, restored.IsSuccess ? "overwrite verification failed (restored)" : "overwrite failed and restore failed: " + restored.Detail);
            }

            gateway.NotifyMediaChanged(target.FilePath, null);
            return Result.Ok;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result.Fail(AtomicFile.MapException(ex), ex.Message);
        }
        finally
        {
            // La copia es la única versión buena si la sobrescritura quedó a medias y no se pudo restaurar
            // (también tras una cancelación): se conserva con su diario y RecoverAsync lo reintenta al arrancar.
            if (!journaled || LooksIntact(target.FilePath, newLength, verifier) || LooksIntact(target.FilePath, originalLength, verifier))
            {
                AtomicFile.DeleteQuietly(journal);
                AtomicFile.DeleteQuietly(backup);
            }
            else
            {
                Logger.Error(LogCategory.Metadata, $"Pista sin restaurar; copia conservada para el próximo arranque: {target.FilePath}");
            }
        }
    }

    /// <summary>Procesa diarios pendientes de una ejecución interrumpida. Devuelve cuántos se resolvieron.</summary>
    public static async Task<int> RecoverAsync(string scratchDirectory, IPlatformFileGateway gateway, IMetadataReader verifier, CancellationToken ct)
    {
        if (!Directory.Exists(scratchDirectory))
        {
            return 0;
        }

        int resolved = 0;
        foreach (string journal in Directory.EnumerateFiles(scratchDirectory, "*" + JournalExtension))
        {
            ct.ThrowIfCancellationRequested();
            if (!TryReadJournal(journal, out StorageLocation target, out string backup, out long newLength, out long originalLength))
            {
                AtomicFile.DeleteQuietly(journal);
                continue;
            }

            bool ok = LooksIntact(target.FilePath, newLength, verifier) || LooksIntact(target.FilePath, originalLength, verifier);
            if (!ok && File.Exists(backup))
            {
                Result restored = await RestoreAsync(gateway, target, backup).ConfigureAwait(false);
                Logger.Warning(LogCategory.Metadata, $"Recuperación de escritura interrumpida en {target.FilePath}: {restored}");
                if (!LooksIntact(target.FilePath, originalLength, verifier))
                {
                    continue; // permiso denegado, SD expulsada…: diario y copia se conservan para reintentarlo
                }
            }

            AtomicFile.DeleteQuietly(journal);
            AtomicFile.DeleteQuietly(backup);
            resolved++;
        }

        // Temporales sin diario (preparados pero nunca confirmados).
        foreach (string file in Directory.EnumerateFiles(scratchDirectory))
        {
            if (!file.EndsWith(JournalExtension, StringComparison.Ordinal) && !File.Exists(Path.ChangeExtension(file, JournalExtension)))
            {
                AtomicFile.DeleteQuietly(file);
            }
        }

        return resolved;
    }

    private static Task<Result> RestoreAsync(IPlatformFileGateway gateway, StorageLocation target, string backup) =>
        gateway.OverwriteContentAsync(target, backup, CancellationToken.None);

    private static bool LooksIntact(string path, long expectedLength, IMetadataReader verifier)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length == expectedLength && verifier.Read(path, CancellationToken.None).IsSuccess;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return false;
        }
    }

    private static void WriteJournal(string journal, StorageLocation target, string backup, long newLength, long originalLength)
    {
        if (target.FilePath.AsSpan().IndexOfAny('\n', '\r') >= 0)
        {
            throw new IOException("journal: line break in path"); // el diario va por líneas: no se podría recuperar
        }

        var sb = new StringBuilder(512);
        sb.Append(target.FilePath).Append('\n')
          .Append(target.ContentUri ?? string.Empty).Append('\n')
          .Append(target.MediaStoreId.ToString(CultureInfo.InvariantCulture)).Append('\n')
          .Append(((int)target.VolumeKind).ToString(CultureInfo.InvariantCulture)).Append('\n')
          .Append(backup).Append('\n')
          .Append(newLength.ToString(CultureInfo.InvariantCulture)).Append('\n')
          .Append(originalLength.ToString(CultureInfo.InvariantCulture)).Append('\n');
        Result r = AtomicFile.WriteAllBytes(journal, Encoding.UTF8.GetBytes(sb.ToString()));
        if (r.IsFailure)
        {
            throw new IOException("journal: " + r.Detail);
        }
    }

    private static bool TryReadJournal(string journal, out StorageLocation target, out string backup, out long newLength, out long originalLength)
    {
        target = default;
        backup = string.Empty;
        newLength = originalLength = -1;
        try
        {
            string[] lines = File.ReadAllLines(journal, Encoding.UTF8);
            if (lines.Length < 7 ||
                !long.TryParse(lines[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long mediaId) ||
                !int.TryParse(lines[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kind) ||
                !long.TryParse(lines[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out newLength) ||
                !long.TryParse(lines[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out originalLength))
            {
                return false;
            }

            target = new StorageLocation(lines[0], lines[1].Length == 0 ? null : lines[1], mediaId, (StorageVolumeKind)kind);
            backup = lines[4];
            return lines[0].Length > 0;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return false;
        }
    }
}
