using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Writing;

namespace MonshouNoMusic.Metadata.Editing;

/// <summary>
/// Servicio de edición de metadatos para la UI. Serializa las escrituras (una a la vez: evita dos
/// reescrituras concurrentes del mismo fichero y limita el uso de disco), valida y sanea la entrada,
/// delega la escritura atómica en <see cref="IMetadataWriter"/>, persiste el resultado en SQLite con
/// la nueva firma (tamaño + mtime) para que el escáner no vuelva a leer el fichero, invalida la caché
/// de carátulas y publica <see cref="LibraryChangedEvent"/> en el hilo principal.
/// </summary>
public sealed class MetadataEditService : IMetadataEditor, IDisposable
{
    private readonly IMetadataWriter _writer;
    private readonly ILibraryRepository _library;
    private readonly IPlatformFileGateway _gateway;
    private readonly AppEventHub _events;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MetadataEditService(IMetadataWriter writer, ILibraryRepository library, IPlatformFileGateway gateway, AppEventHub events)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    /// <summary>Caché a invalidar tras cambiar carátulas (se asigna al crear la caché, en el hilo principal).</summary>
    public IArtworkInvalidator? ArtworkInvalidator { get; set; }

    /// <summary>
    /// Devuelve <c>true</c> si el decodificador C# está leyendo el fichero de esa pista en streaming.
    /// En Scoped Storage la sobrescritura es in situ y corrompería la lectura en curso, así que se
    /// rechaza con <see cref="ErrorCode.FileInUse"/> (la UI pide pausar/cambiar de pista).
    /// </summary>
    public Func<TrackId, bool>? IsTrackStreaming { get; set; }

    public async Task<MetadataEditOutcome> SaveAsync(Track track, TrackMetadata metadata, ArtworkEdit artwork, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(metadata);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SaveCoreAsync(track, metadata, artwork, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<MetadataEditOutcome>> SaveBatchAsync(
        IReadOnlyList<Track> tracks,
        TrackMetadataPatch patch,
        ArtworkEdit artwork,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(patch);
        var outcomes = new List<MetadataEditOutcome>(tracks.Count);
        if (patch.IsEmpty && artwork.IsKeep)
        {
            return outcomes;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    outcomes.Add(new MetadataEditOutcome(tracks[i].Id, Result.Fail(ErrorCode.Cancelled), null));
                    continue;
                }

                Track track = tracks[i];
                outcomes.Add(await SaveCoreAsync(track, patch.ApplyTo(track.Metadata), artwork, cancellationToken).ConfigureAwait(false));
                progress?.Report(i + 1);
            }
        }
        finally
        {
            _gate.Release();
        }

        return outcomes;
    }

    private async Task<MetadataEditOutcome> SaveCoreAsync(Track track, TrackMetadata metadata, ArtworkEdit artwork, CancellationToken ct)
    {
        Result validation = MetadataSanitizer.Validate(metadata);
        if (validation.IsFailure)
        {
            return new MetadataEditOutcome(track.Id, validation, null);
        }

        if (!_writer.CanWrite(track.Audio.Format) && track.Audio.Format != AudioFormat.Unknown)
        {
            return new MetadataEditOutcome(track.Id, Result.Fail(ErrorCode.UnsupportedFormat), null);
        }

        if (IsTrackStreaming?.Invoke(track.Id) == true && !_gateway.CanReplaceInPlace(track.Location))
        {
            return new MetadataEditOutcome(track.Id, Result.Fail(ErrorCode.FileInUse, "track is being streamed"), null);
        }

        TrackMetadata clean = MetadataSanitizer.Sanitize(metadata);
        Result<TagWriteOutcome> written = await _writer.WriteAsync(track, new TagEdit(clean, artwork), ct).ConfigureAwait(false);
        _events.DeferredFileOperations.Enqueue(new FileOperationCompletedEvent(FileOperationKind.WriteMetadata, track.Id, written.Error));
        if (written.IsFailure)
        {
            Logger.Warning(LogCategory.Metadata, $"No se pudieron escribir los tags de {track.Location.FilePath}: {written.Error} {written.Detail}");
            return new MetadataEditOutcome(track.Id, Result.Fail(written.Error, written.Detail), null);
        }

        TagWriteOutcome o = written.Value;
        Track updated = track with
        {
            Metadata = clean,
            Artwork = o.Artwork,
            FileSizeBytes = o.FileSizeBytes,
            FileModifiedUtc = o.FileModifiedUtc,
        };

        Result persisted = await _library.UpsertTracksAsync([updated], ct).ConfigureAwait(false);
        if (persisted.IsFailure)
        {
            // El fichero ya es correcto; la BD se reconciliará en el próximo escaneo (mtime distinto).
            Logger.Error(LogCategory.Database, $"Tags escritos pero la BD no se actualizó: {persisted.Error}");
        }

        if (track.Artwork.IsValid && !track.Artwork.Equals(o.Artwork))
        {
            ArtworkInvalidator?.Invalidate(track.Artwork);
        }

        _events.DeferredLibraryChanged.Enqueue(new LibraryChangedEvent(track.Id, LibraryChangeKind.Updated));
        return new MetadataEditOutcome(track.Id, persisted.IsSuccess ? Result.Ok : persisted, updated);
    }

    public void Dispose() => _gate.Dispose();
}
