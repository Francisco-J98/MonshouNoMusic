using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Tests.Support;

/// <summary>Directorio temporal único por prueba; se borra al terminar.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Join(System.IO.Path.GetTempPath(), "mnm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Join(Path, name);

    public string Sub(string name)
    {
        string p = System.IO.Path.Join(Path, name);
        Directory.CreateDirectory(p);
        return p;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Acceso a los ficheros de <c>tests/Fixtures</c> (copiados junto al ensamblado).</summary>
public static class Fixtures
{
    public static string Root { get; } = Path.Join(AppContext.BaseDirectory, "Fixtures");

    public static string Get(params string[] parts) => Path.Join([Root, .. parts]);

    public static string Flac(string name) => Get("Flac", name);

    /// <summary>Copia la biblioteca de ejemplo (Album + Oculto con .nomedia) a un directorio nuevo.</summary>
    public static string CopyLibrary(string destination)
    {
        CopyDirectory(Get("Library"), destination);
        return destination;
    }

    public static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string f in Directory.GetFiles(source))
        {
            File.Copy(f, Path.Join(destination, Path.GetFileName(f)), overwrite: true);
        }

        foreach (string d in Directory.GetDirectories(source))
        {
            CopyDirectory(d, Path.Join(destination, Path.GetFileName(d)));
        }
    }
}

/// <summary>Medición de asignaciones gestionadas en el hilo actual (base de las pruebas Zero-GC).</summary>
public static class Alloc
{
    /// <summary>
    /// Calienta (JIT, tiered compilation, pools) y mide <paramref name="iterations"/> ejecuciones en dos
    /// rondas, devolviendo la menor. Una asignación real por operación aparece en ambas rondas; una
    /// asignación perezosa única del runtime (p. ej. el evento de espera que <c>Monitor</c> crea la
    /// primera vez que un lock sufre contención con otro hilo) solo en una, y no es un fallo Zero-GC.
    /// </summary>
    public static long Measure(Action action, int iterations = 1000, int warmup = 200)
    {
        for (int i = 0; i < warmup; i++)
        {
            action();
        }

        long best = long.MaxValue;
        for (int round = 0; round < 2; round++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++)
            {
                action();
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - start);
        }

        return best;
    }
}

/// <summary>Pasarela de ficheros de escritorio para pruebas (operaciones directas con File/Directory).</summary>
public sealed class DirectGateway(bool canReplaceInPlace = true) : IPlatformFileGateway
{
    public int MediaNotifications { get; private set; }

    public bool CanReplaceInPlace(in StorageLocation location) => canReplaceInPlace;

    public Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken)
    {
        using (FileStream src = File.OpenRead(preparedFilePath))
        using (var dst = new FileStream(location.FilePath, FileMode.Truncate, FileAccess.Write))
        {
            src.CopyTo(dst);
        }

        return Task.FromResult(Result.Ok);
    }

    public Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken)
    {
        File.Delete(location.FilePath);
        return Task.FromResult(Result.Ok);
    }

    public Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken)
    {
        string target = Path.Join(Path.GetDirectoryName(location.FilePath), newFileName);
        File.Move(location.FilePath, target);
        return Task.FromResult(Result<string>.Ok(target));
    }

    public Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationDirectory);
        string target = Path.Join(destinationDirectory, Path.GetFileName(location.FilePath));
        File.Move(location.FilePath, target);
        return Task.FromResult(Result<string>.Ok(target));
    }

    public void NotifyMediaChanged(string oldPath, string? newPath) => MediaNotifications++;
}

public sealed class CountingInvalidator : IArtworkInvalidator
{
    public int Count { get; private set; }

    public void Invalidate(ArtworkKey key) => Count++;
}

public static class TrackFactory
{
    public static Track Make(int i, string? path = null, string genre = "Rock", int seconds = 180, AudioFormat format = AudioFormat.Mp3) => new()
    {
        Id = TrackId.None,
        Location = StorageLocation.FromPath(path ?? $"/music/{i % 50}/track{i}.mp3"),
        Metadata = TrackMetadata.Empty with
        {
            Title = "Título " + i,
            Artist = "Artista " + (i % 37),
            Album = "Álbum " + (i % 91),
            Genre = genre,
            Year = 1970 + (i % 50),
            TrackNumber = (i % 12) + 1,
        },
        Audio = new AudioProperties(format, TimeSpan.FromSeconds(seconds), 44100, 2, 16, 320),
        FileSizeBytes = 1000 + i,
        FileModifiedUtc = DateTime.UtcNow,
        DateAddedUtc = DateTime.UtcNow,
    };
}
