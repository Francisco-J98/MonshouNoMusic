using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Metadata;

/// <summary>Resultado completo de lectura de un fichero.</summary>
public sealed record MetadataReadResult(TrackMetadata Metadata, AudioProperties Audio, ReplayGainInfo ReplayGain, bool HasEmbeddedArtwork);

/// <summary>Lector de tags (ID3v2.3/2.4, Vorbis Comments, FLAC). Tolerante a ficheros corruptos.</summary>
public interface IMetadataReader
{
    bool CanRead(AudioFormat format);

    /// <summary>Lee metadatos; nunca lanza ante datos corruptos (devuelve <see cref="ErrorCode.CorruptFile"/>).</summary>
    Result<MetadataReadResult> Read(string filePath, CancellationToken cancellationToken);

    /// <summary>Extrae la carátula embebida en un buffer alquilado (el llamador lo devuelve al pool).</summary>
    Result<ArtworkData> ReadArtwork(string filePath, CancellationToken cancellationToken);
}

/// <summary>
/// Escritor de tags de bajo nivel. Reescribe el fichero completo en un temporal, lo verifica
/// releyéndolo y solo entonces lo confirma de forma atómica (<c>File.Replace</c> en el mismo
/// directorio) o, en Android con Scoped Storage, mediante <c>MediaStore</c> con copia de seguridad.
/// </summary>
public interface IMetadataWriter
{
    bool CanWrite(AudioFormat format);

    /// <summary>Aplica <paramref name="edit"/> al fichero de <paramref name="track"/>.</summary>
    Task<Result<TagWriteOutcome>> WriteAsync(Track track, TagEdit edit, CancellationToken cancellationToken);
}

/// <summary>Resultado físico de una escritura de tags: datos del fichero ya confirmado.</summary>
public readonly record struct TagWriteOutcome(long FileSizeBytes, DateTime FileModifiedUtc, ArtworkKey Artwork, bool HasEmbeddedArtwork);

/// <summary>
/// Edición de alto nivel: valida y sanea la entrada, escribe el fichero, actualiza SQLite, invalida
/// la caché de carátulas y publica <c>LibraryChangedEvent</c>. Punto de entrada de la UI.
/// </summary>
public interface IMetadataEditor
{
    /// <summary>Guarda metadatos y, opcionalmente, la carátula de una pista.</summary>
    Task<MetadataEditOutcome> SaveAsync(Track track, TrackMetadata metadata, ArtworkEdit artwork, CancellationToken cancellationToken);

    /// <summary>Edición múltiple: aplica solo los campos presentes en <paramref name="patch"/> a cada pista.</summary>
    Task<IReadOnlyList<MetadataEditOutcome>> SaveBatchAsync(
        IReadOnlyList<Track> tracks,
        TrackMetadataPatch patch,
        ArtworkEdit artwork,
        IProgress<int>? progress,
        CancellationToken cancellationToken);
}

/// <summary>Resultado de editar una pista. <see cref="Updated"/> es la entidad persistida tras el cambio.</summary>
public readonly record struct MetadataEditOutcome(TrackId TrackId, Result Result, Track? Updated);

/// <summary>
/// Caché LRU de texturas de carátula. Genérica para que Core no dependa de Godot:
/// la implementación usa <c>ImageTexture</c>.
/// </summary>
public interface IArtworkCache<TTexture> : IArtworkInvalidator where TTexture : class
{
    int Capacity { get; }

    int Count { get; }

    /// <summary>Consulta sin asignaciones (hot-path de la lista virtualizada).</summary>
    bool TryGet(ArtworkKey key, int targetSizePx, out TTexture? texture);

    /// <summary>
    /// Solicita carga asíncrona (memoria → disco → fichero de audio). La textura se crea en el hilo
    /// principal y se notifica con <c>ArtworkLoadedEvent</c>. Las peticiones repetidas se agrupan.
    /// </summary>
    void Request(ArtworkKey key, TrackId sourceTrack, int targetSizePx);

    /// <summary>Vacía la memoria (las miniaturas en disco se conservan).</summary>
    void Clear();

    /// <summary>Vacía la memoria y borra también las miniaturas en disco.</summary>
    void ClearDisk();
}

/// <summary>Invalidación de carátulas tras una edición (no depende del tipo de textura).</summary>
public interface IArtworkInvalidator
{
    /// <summary>Elimina de memoria y disco todas las variantes de una carátula.</summary>
    void Invalidate(ArtworkKey key);
}

/// <summary>Origen de bytes de carátula para la caché (normalmente la pista en la biblioteca).</summary>
public interface IArtworkSource
{
    ValueTask<Result<ArtworkData>> LoadAsync(ArtworkKey key, TrackId track, CancellationToken cancellationToken);
}
