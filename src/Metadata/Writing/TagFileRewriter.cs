using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Utils.Hashing;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Orquestador de escritura atómica de tags:
/// <list type="number">
/// <item>Detecta el formato por contenido (no por extensión) y comprueba espacio libre.</item>
/// <item>Genera el fichero completo en un temporal: en el MISMO directorio si la plataforma permite
/// reemplazar (desktop, Android ≤ 9, ficheros propios) o en la caché de la app (Android 10+).</item>
/// <item>Verifica el temporal releyéndolo con el lector de la app (formato, duración, campos y carátula).</item>
/// <item>Confirma: <c>File.Replace</c> (atómico) o, en Scoped Storage, sobrescritura vía MediaStore
/// con copia de seguridad previa y restauración automática si algo falla.</item>
/// </list>
/// Si cualquier paso falla, el fichero original no se modifica (o se restaura) y el temporal se borra.
/// </summary>
public sealed class TagFileRewriter : IMetadataWriter
{
    private const long FreeSpaceMargin = 4L << 20;
    private const double DurationToleranceSeconds = 0.6;

    private readonly IPlatformFileGateway _gateway;
    private readonly IMetadataReader _verifier;
    private readonly string _scratchDirectory;
    private readonly IFormatTagWriter[] _writers =
    [
        new FlacTagWriter(),
        new Mp3TagWriter(),
        new OggVorbisTagWriter(),
        new WavTagWriter(),
    ];

    public TagFileRewriter(IPlatformFileGateway gateway, IMetadataReader verifier, string cacheDirectory)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _scratchDirectory = Path.Join(cacheDirectory, "tagwrite");
    }

    public bool CanWrite(AudioFormat format) => FindWriter(format) is not null;

    /// <summary>
    /// Restaura escrituras vía MediaStore interrumpidas (cierre forzado a mitad de copia) y limpia
    /// temporales huérfanos. Llamar una vez al arrancar, antes del escaneo.
    /// </summary>
    public Task<int> RecoverInterruptedAsync(CancellationToken cancellationToken) =>
        OverwriteJournal.RecoverAsync(_scratchDirectory, _gateway, _verifier, cancellationToken);

    public Task<Result<TagWriteOutcome>> WriteAsync(Track track, TagEdit edit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(edit);
        return Task.Run(() => WriteCoreAsync(track, edit, cancellationToken), cancellationToken);
    }

    private async Task<Result<TagWriteOutcome>> WriteCoreAsync(Track track, TagEdit edit, CancellationToken ct)
    {
        string path = track.Location.FilePath;
        if (!File.Exists(path))
        {
            return Result<TagWriteOutcome>.Fail(ErrorCode.FileNotFound, path);
        }

        Result valid = MetadataSanitizer.Validate(edit.Metadata);
        if (valid.IsFailure)
        {
            return Result<TagWriteOutcome>.Fail(valid.Error, valid.Detail);
        }

        Result<TagWriteModel> modelResult = TagWriteModel.Create(edit);
        if (modelResult.IsFailure)
        {
            return Result<TagWriteOutcome>.Fail(modelResult.Error, modelResult.Detail);
        }

        TagWriteModel model = modelResult.Value!;
        AudioFormat format;
        long originalLength;
        try
        {
            using FileStream probe = MetadataStream.OpenRead(path);
            originalLength = probe.Length;
            format = BasicMetadataReader.DetectAndPosition(probe, out _);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<TagWriteOutcome>.Fail(AtomicFile.MapException(ex), ex.Message);
        }

        IFormatTagWriter? writer = FindWriter(format);
        if (writer is null)
        {
            return Result<TagWriteOutcome>.Fail(ErrorCode.UnsupportedFormat, format.ToString());
        }

        bool inPlace = _gateway.CanReplaceInPlace(track.Location);
        string tempPath;
        try
        {
            if (inPlace)
            {
                tempPath = AtomicFile.CreateTempPath(path);
            }
            else
            {
                Directory.CreateDirectory(_scratchDirectory);
                tempPath = Path.Join(_scratchDirectory, Guid.NewGuid().ToString("N") + Path.GetExtension(path));
            }
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<TagWriteOutcome>.Fail(AtomicFile.MapException(ex), ex.Message);
        }

        long needed = originalLength + edit.Artwork.Data.Length + FreeSpaceMargin;
        if (!HasFreeSpace(tempPath, needed))
        {
            return Result<TagWriteOutcome>.Fail(ErrorCode.DiskFull, needed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        try
        {
            Result produced = Produce(writer, path, tempPath, model, ct);
            if (produced.IsFailure)
            {
                return Result<TagWriteOutcome>.Fail(produced.Error, produced.Detail);
            }

            Result verified = Verify(tempPath, format, track, model, ct, out bool hasArtwork);
            if (verified.IsFailure)
            {
                Logger.Error(LogCategory.Metadata, $"Verificación de tags fallida en {path}: {verified.Detail}");
                return Result<TagWriteOutcome>.Fail(ErrorCode.MetadataWriteFailed, verified.Detail);
            }

            Result committed = inPlace
                ? AtomicFile.CommitTemp(tempPath, path)
                : await OverwriteJournal.OverwriteWithBackupAsync(_scratchDirectory, _gateway, _verifier, track.Location, tempPath, ct).ConfigureAwait(false);
            if (committed.IsFailure)
            {
                return Result<TagWriteOutcome>.Fail(committed.Error, committed.Detail);
            }

            if (inPlace)
            {
                _gateway.NotifyMediaChanged(path, null);
            }

            var info = new FileInfo(path);
            info.Refresh();
            DateTime modified = info.LastWriteTimeUtc;
            ArtworkKey key = hasArtwork ? new ArtworkKey(Fnv1a64.ArtworkKeyForFile(path, modified.Ticks)) : ArtworkKey.None;
            Logger.Info(LogCategory.Metadata, $"Tags escritos ({format}) en {path}");
            return Result<TagWriteOutcome>.Ok(new TagWriteOutcome(info.Length, modified, key, hasArtwork));
        }
        catch (OperationCanceledException)
        {
            return Result<TagWriteOutcome>.Fail(ErrorCode.Cancelled);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<TagWriteOutcome>.Fail(AtomicFile.MapException(ex), ex.Message);
        }
        finally
        {
            AtomicFile.DeleteQuietly(tempPath);
        }
    }

    private static Result Produce(IFormatTagWriter writer, string path, string tempPath, TagWriteModel model, CancellationToken ct)
    {
        try
        {
            using FileStream source = MetadataStream.OpenRead(path);
            using var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024, FileOptions.None);
            writer.Rewrite(source, destination, model, ct);
            destination.Flush(flushToDisk: true);
            return Result.Ok;
        }
        catch (TagWriteException ex)
        {
            return Result.Fail(ex.Error, ex.Message);
        }
        catch (EndOfStreamException ex)
        {
            return Result.Fail(ErrorCode.TruncatedFile, ex.Message);
        }
    }

    /// <summary>Relee el temporal: mismo formato, misma duración y los campos que se pidieron.</summary>
    private Result Verify(string tempPath, AudioFormat format, Track track, TagWriteModel model, CancellationToken ct, out bool hasArtwork)
    {
        hasArtwork = false;
        Result<MetadataReadResult> read = _verifier.Read(tempPath, ct);
        if (read.IsFailure || read.Value is null)
        {
            return Result.Fail(ErrorCode.MetadataWriteFailed, "re-read failed: " + read.Error);
        }

        MetadataReadResult r = read.Value;
        hasArtwork = r.HasEmbeddedArtwork;
        if (r.Audio.Format != format)
        {
            return Result.Fail(ErrorCode.MetadataWriteFailed, "format changed");
        }

        TimeSpan before = track.Audio.Duration;
        if (before > TimeSpan.Zero && r.Audio.Duration > TimeSpan.Zero &&
            Math.Abs((before - r.Audio.Duration).TotalSeconds) > DurationToleranceSeconds)
        {
            return Result.Fail(ErrorCode.MetadataWriteFailed, "duration changed");
        }

        TrackMetadata expected = model.Metadata;
        TrackMetadata actual = r.Metadata;
        if ((expected.Title.Length > 0 && !Same(expected.Title, actual.Title)) ||
            !Same(expected.Artist, actual.Artist) ||
            !Same(expected.Album, actual.Album) ||
            !Same(expected.AlbumArtist, actual.AlbumArtist) ||
            !Same(expected.Genre, actual.Genre, IsId3GenreReference(expected.Genre)) ||
            (expected.Year != 0 && expected.Year != actual.Year) ||
            expected.TrackNumber != actual.TrackNumber)
        {
            return Result.Fail(ErrorCode.MetadataWriteFailed, "fields mismatch after re-read");
        }

        if (model.Artwork.Kind == ArtworkEditKind.Replace && !r.HasEmbeddedArtwork)
        {
            return Result.Fail(ErrorCode.MetadataWriteFailed, "artwork missing after re-read");
        }

        if (model.Artwork.Kind == ArtworkEditKind.Remove && r.HasEmbeddedArtwork)
        {
            return Result.Fail(ErrorCode.MetadataWriteFailed, "artwork still present");
        }

        return Result.Ok;
    }

    private static bool Same(string expected, string actual, bool lenient = false) =>
        lenient || string.Equals(expected, actual, StringComparison.Ordinal);

    /// <summary>"17" o "(17)" se normalizan al nombre ID3v1 al leer: no se comparan literalmente.</summary>
    private static bool IsId3GenreReference(string genre) =>
        genre.Length > 0 && (genre[0] == '(' || (genre.Length <= 3 && char.IsAsciiDigit(genre[0])));

    private IFormatTagWriter? FindWriter(AudioFormat format)
    {
        foreach (IFormatTagWriter w in _writers)
        {
            if (w.Format == format)
            {
                return w;
            }
        }

        return null;
    }

    private static bool HasFreeSpace(string path, long needed)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return true;
            }

            var drive = new DriveInfo(root);
            return !drive.IsReady || drive.AvailableFreeSpace >= needed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return true; // sin información: la escritura detectará ENOSPC y no tocará el original
        }
    }
}
