using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Storage;

/// <summary>
/// Escáner multihilo (productor de rutas → <c>Channel&lt;T&gt;</c> → lectores de metadatos →
/// escritor por lotes). Publica progreso mediante <c>LibraryScanProgressEvent</c>.
/// </summary>
public interface ILibraryScanner
{
    bool IsScanning { get; }

    LibraryScanProgress Progress { get; }

    /// <summary>Escanea todas las carpetas habilitadas. <paramref name="fullRescan"/> ignora la caché de mtime.</summary>
    Task<Result<LibraryScanProgress>> ScanAsync(bool fullRescan, CancellationToken cancellationToken);

    /// <summary>Escanea solo una carpeta (tras añadirla).</summary>
    Task<Result<LibraryScanProgress>> ScanFolderAsync(LibraryFolder folder, CancellationToken cancellationToken);

    void Cancel();
}
