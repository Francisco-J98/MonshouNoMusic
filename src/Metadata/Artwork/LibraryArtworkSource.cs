using System;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Metadata.Artwork;

/// <summary>
/// Origen de carátulas de la biblioteca: resuelve la ruta de la pista en SQLite y extrae la imagen
/// embebida (o <c>cover.jpg</c>/<c>folder.jpg</c> de la carpeta) con el lector de metadatos.
/// </summary>
public sealed class LibraryArtworkSource(ILibraryRepository library, IMetadataReader reader) : IArtworkSource
{
    private readonly ILibraryRepository _library = library ?? throw new ArgumentNullException(nameof(library));
    private readonly IMetadataReader _reader = reader ?? throw new ArgumentNullException(nameof(reader));

    public async ValueTask<Result<ArtworkData>> LoadAsync(ArtworkKey key, TrackId track, CancellationToken cancellationToken)
    {
        if (!track.IsValid)
        {
            return Result<ArtworkData>.Fail(ErrorCode.InvalidArgument, "track");
        }

        Track? entity = await _library.GetTrackAsync(track, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            return Result<ArtworkData>.Fail(ErrorCode.FileNotFound, "track not in library");
        }

        return _reader.ReadArtwork(entity.Location.FilePath, cancellationToken);
    }
}
