using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Utils.IO;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.Platform.GodotEngine.Artwork;

/// <summary>
/// Caché LRU de <see cref="ImageTexture"/> en tres niveles: memoria (LRU por número de entradas y
/// presupuesto de bytes de VRAM) → miniaturas JPEG en disco (<c>cache/artwork</c>) → extracción del
/// fichero de audio. La decodificación y el escalado (Lanczos) se hacen en hilos de fondo; la
/// creación de la textura (GPU) se hace en el hilo principal en <see cref="Pump"/>, con un máximo de
/// subidas por frame para no provocar tirones durante el scroll.
/// <para><b>Zero-GC:</b> <see cref="TryGet"/> no asigna (estructuras indexadas por arrays
/// preasignados y una lista doblemente enlazada de índices).</para>
/// </summary>
public sealed class ArtworkTextureCache : IArtworkCache<ImageTexture>, IDisposable
{
    /// <summary>Tamaños normalizados: las peticiones se redondean hacia arriba para maximizar aciertos.</summary>
    private static readonly int[] s_buckets = [64, 128, 256, 512, 1024];

    private readonly IArtworkSource _source;
    private readonly AppEventHub _events;
    private readonly string _diskDirectory;
    private readonly int _maxUploadsPerFrame;

    // --- LRU (solo hilo principal)
    private readonly Dictionary<CacheKey, int> _map;
    private readonly CacheKey[] _keys;
    private readonly ImageTexture?[] _textures;
    private readonly long[] _bytes;
    private readonly int[] _prev;
    private readonly int[] _next;
    private readonly Stack<int> _free;
    private int _head = -1;
    private int _tail = -1;
    private long _totalBytes;

    // --- Trabajo en segundo plano
    // Pendientes en pila acotada: se atiende primero lo último pedido (lo que el usuario está viendo) y, si se
    // llena, se descarta lo más antiguo. Antes era una cola FIFO sin límite: tras un desplazamiento largo por una
    // biblioteca grande, las carátulas visibles esperaban detrás de miles de filas que ya habían salido de pantalla.
    private const int MaxPendingJobs = 160;
    private readonly Job[] _pending = new Job[MaxPendingJobs];
    private int _pendingStart;
    private int _pendingCount;
    private readonly Lock _pendingLock = new();
    private readonly SemaphoreSlim _pendingSignal = new(0);
    private readonly ConcurrentQueue<Decoded> _ready = new();
    private readonly HashSet<CacheKey> _inFlight = new(256);
    private readonly Lock _inFlightLock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task[] _workers;
    private int _diskGeneration;

    public ArtworkTextureCache(IArtworkSource source, AppEventHub events, string cacheDirectory, int capacity, long byteBudget, int workerCount = 2, int maxUploadsPerFrame = 3)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(byteBudget, 1L << 20);
        Capacity = capacity;
        ByteBudget = byteBudget;
        _maxUploadsPerFrame = Math.Max(1, maxUploadsPerFrame);
        _diskDirectory = Path.Join(cacheDirectory, "artwork");
        _map = new Dictionary<CacheKey, int>(capacity);
        _keys = new CacheKey[capacity];
        _textures = new ImageTexture?[capacity];
        _bytes = new long[capacity];
        _prev = new int[capacity];
        _next = new int[capacity];
        _free = new Stack<int>(capacity);
        for (int i = capacity - 1; i >= 0; i--)
        {
            _free.Push(i);
        }

        try
        {
            Directory.CreateDirectory(_diskDirectory);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            Logger.Warning(LogCategory.Artwork, $"Caché de carátulas en disco no disponible: {ex.Message}");
        }

        DiskBudgetBytes = Math.Max(16L << 20, byteBudget * 4);
        _ = Task.Run(PruneDisk);
        _workers = new Task[Math.Clamp(workerCount, 1, 4)];
        for (int i = 0; i < _workers.Length; i++)
        {
            _workers[i] = Task.Factory.StartNew(WorkerLoop, _cts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        }
    }

    public int Capacity { get; }

    public long ByteBudget { get; }

    public int Count => _map.Count;

    /// <summary>
    /// Tope de la caché de miniaturas en disco. Cada pista tiene su propia miniatura por tamaño, así que una
    /// biblioteca grande llegaba a ocupar cientos de MB sin límite; al arrancar se borran las más antiguas.
    /// </summary>
    public long DiskBudgetBytes { get; }

    private void PruneDisk()
    {
        try
        {
            var directory = new DirectoryInfo(_diskDirectory);
            if (!directory.Exists)
            {
                return;
            }

            var files = new List<FileInfo>(directory.EnumerateFiles("*.jpg"));
            long total = 0;
            foreach (FileInfo f in files)
            {
                total += f.Length;
            }

            if (total <= DiskBudgetBytes)
            {
                return;
            }

            files.Sort(static (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            long target = DiskBudgetBytes * 3 / 4;
            int removed = 0;
            foreach (FileInfo f in files)
            {
                if (total <= target || _cts.IsCancellationRequested)
                {
                    break;
                }

                long length = f.Length;
                if (AtomicFile.DeleteQuietly(f.FullName))
                {
                    total -= length;
                    removed++;
                }
            }

            Logger.Info(LogCategory.Artwork, $"Caché de carátulas en disco recortada: {removed} miniaturas borradas");
        }
        catch (Exception ex)
        {
            Logger.Debug(LogCategory.Artwork, $"No se pudo recortar la caché en disco: {ex.Message}");
        }
    }

    public long TotalBytes => _totalBytes;

    public static int NormalizeSize(int requestedPx)
    {
        foreach (int bucket in s_buckets)
        {
            if (requestedPx <= bucket)
            {
                return bucket;
            }
        }

        return s_buckets[^1];
    }

    /// <summary>Hilo principal. Sin asignaciones.</summary>
    public bool TryGet(ArtworkKey key, int targetSizePx, out ImageTexture? texture)
    {
        var cacheKey = new CacheKey(key.Hash, NormalizeSize(targetSizePx));
        if (key.IsValid && _map.TryGetValue(cacheKey, out int index))
        {
            MoveToFront(index);
            texture = _textures[index];
            return texture is not null;
        }

        texture = null;
        return false;
    }

    /// <summary>Hilo principal. Las peticiones duplicadas o ya en memoria se ignoran.</summary>
    public void Request(ArtworkKey key, TrackId sourceTrack, int targetSizePx)
    {
        if (!key.IsValid || _cts.IsCancellationRequested)
        {
            return;
        }

        var cacheKey = new CacheKey(key.Hash, NormalizeSize(targetSizePx));
        if (_map.ContainsKey(cacheKey))
        {
            return;
        }

        lock (_inFlightLock)
        {
            if (!_inFlight.Add(cacheKey))
            {
                return;
            }
        }

        var job = new Job(cacheKey, sourceTrack, Volatile.Read(ref _diskGeneration));
        bool dropped = false;
        CacheKey droppedKey = default;
        lock (_pendingLock)
        {
            if (_pendingCount == MaxPendingJobs)
            {
                droppedKey = _pending[_pendingStart].Key;
                dropped = true;
                _pendingStart = (_pendingStart + 1) % MaxPendingJobs;
                _pendingCount--;
            }

            _pending[(_pendingStart + _pendingCount) % MaxPendingJobs] = job;
            _pendingCount++;
        }

        if (dropped)
        {
            // Sin semáforo nuevo: el hueco del descartado lo ocupa el recién llegado. Se podrá volver a pedir.
            lock (_inFlightLock)
            {
                _inFlight.Remove(droppedKey);
            }
        }
        else
        {
            _pendingSignal.Release();
        }
    }

    /// <summary>Trabajos en espera (diagnóstico y pruebas).</summary>
    public int PendingJobs
    {
        get
        {
            lock (_pendingLock)
            {
                return _pendingCount;
            }
        }
    }

    private bool TryTakeNewest(out Job job)
    {
        lock (_pendingLock)
        {
            if (_pendingCount == 0)
            {
                job = default;
                return false;
            }

            _pendingCount--;
            job = _pending[(_pendingStart + _pendingCount) % MaxPendingJobs];
            return true;
        }
    }

    /// <summary>
    /// Hilo principal, una vez por frame: crea las texturas decodificadas (máx. N por frame) y publica
    /// <see cref="ArtworkLoadedEvent"/>. Devuelve cuántas se procesaron.
    /// </summary>
    public int Pump()
    {
        int processed = 0;
        while (processed < _maxUploadsPerFrame && _ready.TryDequeue(out Decoded item))
        {
            processed++;
            lock (_inFlightLock)
            {
                _inFlight.Remove(item.Key);
            }

            if (item.Image is null)
            {
                _events.ArtworkLoaded.Publish(new ArtworkLoadedEvent(new ArtworkKey(item.Key.Hash), item.Key.Size, false));
                continue;
            }

            // Una edición genera una clave nueva (ruta + mtime): aunque esta clave se invalidara durante
            // la decodificación, nadie volverá a pedirla y el LRU la expulsará.
            ImageTexture texture = ImageTexture.CreateFromImage(item.Image);
            long bytes = (long)item.Image.GetWidth() * item.Image.GetHeight() * 4;
            item.Image.Dispose();
            Insert(item.Key, texture, bytes);
            _events.ArtworkLoaded.Publish(new ArtworkLoadedEvent(new ArtworkKey(item.Key.Hash), item.Key.Size, true));
        }

        return processed;
    }

    /// <summary>Hilo principal. Elimina todas las variantes (memoria y disco) de una carátula.</summary>
    public void Invalidate(ArtworkKey key)
    {
        if (!key.IsValid)
        {
            return;
        }

        Interlocked.Increment(ref _diskGeneration);
        foreach (int bucket in s_buckets)
        {
            var cacheKey = new CacheKey(key.Hash, bucket);
            if (_map.TryGetValue(cacheKey, out int index))
            {
                Evict(index);
            }

            AtomicFile.DeleteQuietly(DiskPath(cacheKey));
        }
    }

    /// <summary>Hilo principal. Vacía la memoria (las miniaturas en disco se conservan).</summary>
    public void Clear()
    {
        while (_tail >= 0)
        {
            Evict(_tail);
        }
    }

    /// <summary>Borra también las miniaturas en disco (ajustes → "liberar espacio").</summary>
    public void ClearDisk()
    {
        Clear();
        Interlocked.Increment(ref _diskGeneration);
        try
        {
            foreach (string file in Directory.EnumerateFiles(_diskDirectory, "*.jpg"))
            {
                AtomicFile.DeleteQuietly(file);
            }
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            Logger.Warning(LogCategory.Artwork, $"No se pudo vaciar la caché en disco: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            Task.WaitAll(_workers, TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Cancelación esperada.
        }

        while (_ready.TryDequeue(out Decoded item))
        {
            item.Image?.Dispose();
        }

        Clear();
        _cts.Dispose();
    }

    // ------------------------------------------------------------------ LRU

    private void Insert(CacheKey key, ImageTexture texture, long bytes)
    {
        if (_map.TryGetValue(key, out int existing))
        {
            Evict(existing);
        }

        while (_free.Count == 0 || (_totalBytes + bytes > ByteBudget && _tail >= 0))
        {
            Evict(_tail);
        }

        int index = _free.Pop();
        _keys[index] = key;
        _textures[index] = texture;
        _bytes[index] = bytes;
        _totalBytes += bytes;
        _map[key] = index;
        _prev[index] = -1;
        _next[index] = _head;
        if (_head >= 0)
        {
            _prev[_head] = index;
        }

        _head = index;
        if (_tail < 0)
        {
            _tail = index;
        }
    }

    private void MoveToFront(int index)
    {
        if (index == _head)
        {
            return;
        }

        Unlink(index);
        _prev[index] = -1;
        _next[index] = _head;
        if (_head >= 0)
        {
            _prev[_head] = index;
        }

        _head = index;
        if (_tail < 0)
        {
            _tail = index;
        }
    }

    private void Unlink(int index)
    {
        int p = _prev[index];
        int n = _next[index];
        if (p >= 0)
        {
            _next[p] = n;
        }
        else
        {
            _head = n;
        }

        if (n >= 0)
        {
            _prev[n] = p;
        }
        else
        {
            _tail = p;
        }
    }

    private void Evict(int index)
    {
        Unlink(index);
        _map.Remove(_keys[index]);
        _totalBytes -= _bytes[index];
        // RefCounted: si un TextureRect aún la usa, la referencia nativa la mantiene viva.
        _textures[index]?.Dispose();
        _textures[index] = null;
        _bytes[index] = 0;
        _free.Push(index);
    }

    // ------------------------------------------------------------------ Workers

    private async Task WorkerLoop()
    {
        CancellationToken ct = _cts.Token;
        try
        {
            while (true)
            {
                await _pendingSignal.WaitAsync(ct).ConfigureAwait(false);
                if (!TryTakeNewest(out Job job))
                {
                    continue;
                }

                Image? image = null;
                try
                {
                    image = await LoadAsync(job, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Cualquier fallo (E/S, base de datos, imagen que rompe el decodificador) afecta solo a esta
                    // carátula. Antes una excepción no prevista terminaba el hilo y, al caer todos, las carátulas
                    // dejaban de cargarse hasta reiniciar la app.
                    Logger.Debug(LogCategory.Artwork, $"Carátula no disponible: {ex.GetType().Name}: {ex.Message}");
                }

                _ready.Enqueue(new Decoded(job.Key, image));
            }
        }
        catch (OperationCanceledException)
        {
            // Cierre.
        }
    }

    private async Task<Image?> LoadAsync(Job job, CancellationToken ct)
    {
        string diskPath = DiskPath(job.Key);
        if (File.Exists(diskPath))
        {
            byte[] cached = await File.ReadAllBytesAsync(diskPath, ct).ConfigureAwait(false);
            var thumb = new Image();
            if (thumb.LoadJpgFromBuffer(cached) == Error.Ok && !thumb.IsEmpty())
            {
                return thumb;
            }

            thumb.Dispose();
            AtomicFile.DeleteQuietly(diskPath); // miniatura corrupta: se regenera
        }

        Result<ArtworkData> data = await _source.LoadAsync(new ArtworkKey(job.Key.Hash), job.Track, ct).ConfigureAwait(false);
        if (data.IsFailure)
        {
            return null;
        }

        ArtworkData artwork = data.Value;
        try
        {
            var image = new Image();
            Error error = artwork.MimeType switch
            {
                ArtworkMimeType.Jpeg => image.LoadJpgFromBuffer(artwork.Bytes),
                ArtworkMimeType.Png => image.LoadPngFromBuffer(artwork.Bytes),
                ArtworkMimeType.WebP => image.LoadWebpFromBuffer(artwork.Bytes),
                ArtworkMimeType.Bmp => image.LoadBmpFromBuffer(artwork.Bytes),
                _ => Error.FileUnrecognized,
            };

            if (error != Error.Ok || image.IsEmpty() || image.GetWidth() > ArtworkEditor.MaxSourceDimension || image.GetHeight() > ArtworkEditor.MaxSourceDimension)
            {
                image.Dispose();
                return null;
            }

            if (image.IsCompressed())
            {
                image.Decompress();
            }

            if (image.GetFormat() != Image.Format.Rgb8)
            {
                image.Convert(Image.Format.Rgb8);
            }

            // Recorte central cuadrado + escalado a la cubeta pedida (solo reducir).
            int w = image.GetWidth();
            int h = image.GetHeight();
            if (w != h)
            {
                CropRegion square = ArtworkCropMath.FitSquare(w, h);
                Image cropped = image.GetRegion(new Rect2I((int)square.X, (int)square.Y, (int)square.Size, (int)square.Size));
                image.Dispose();
                image = cropped;
            }

            int side = Math.Min(image.GetWidth(), job.Key.Size);
            if (side != image.GetWidth())
            {
                image.Resize(side, side, Image.Interpolation.Lanczos);
            }

            if (job.Generation == Volatile.Read(ref _diskGeneration))
            {
                byte[] jpg = image.SaveJpgToBuffer(0.88f);
                if (jpg.Length > 0)
                {
                    AtomicFile.WriteAllBytes(diskPath, jpg);
                }
            }

            return image;
        }
        finally
        {
            if (artwork.Buffer is { Length: > 0 })
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(artwork.Buffer);
            }
        }
    }

    private string DiskPath(CacheKey key) =>
        Path.Join(_diskDirectory, key.Hash.ToString("x16", CultureInfo.InvariantCulture) + "_" + key.Size.ToString(CultureInfo.InvariantCulture) + ".jpg");

    private readonly record struct CacheKey(ulong Hash, int Size);

    private readonly record struct Job(CacheKey Key, TrackId Track, int Generation);

    private readonly record struct Decoded(CacheKey Key, Image? Image);
}
