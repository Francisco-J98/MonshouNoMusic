using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Utils.Hashing;
using MonshouNoMusic.Utils.IO;
using MonshouNoMusic.Utils.Time;

namespace MonshouNoMusic.Storage.Scanning;

/// <summary>
/// Escáner de biblioteca multihilo en tres etapas comunicadas por <see cref="Channel{T}"/>:
/// <list type="number">
/// <item>Enumerador (1 hilo): recorre las carpetas monitorizadas, respeta <c>.nomedia</c>, ignora
/// carpetas inaccesibles y enlaces simbólicos, y descarta ficheros cuya firma (tamaño + mtime) no cambió.</item>
/// <item>Lectores de metadatos (N hilos): leen tags y propiedades técnicas en paralelo.</item>
/// <item>Escritor (1 hilo): persiste en lotes transaccionales de <see cref="BatchSize"/> pistas.</item>
/// </list>
/// Al terminar elimina de la base de datos las pistas cuyos ficheros ya no existen, pero solo en
/// carpetas cuya raíz sigue accesible (una SD expulsada no borra su biblioteca).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "SemaphoreSlim sin AvailableWaitHandle no tiene recursos nativos que liberar; el escáner vive lo que la app.")]
public sealed class LibraryScanner : ILibraryScanner
{
    public const int BatchSize = 256;
    private const int PathChannelCapacity = 1024;
    private const int TrackChannelCapacity = BatchSize * 4;
    private const double ProgressIntervalSeconds = 0.25;
    private const string NoMediaFileName = ".nomedia";

    private readonly ILibraryRepository _repository;
    private readonly IMetadataReader _reader;
    private readonly AppEventHub _events;
    private readonly int _workerCount;
    private readonly Lock _progressLock = new();
    private CancellationTokenSource? _scanCts;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _scanning;
    private LibraryScanProgress _progress;
    private long _lastPublish;

    public LibraryScanner(ILibraryRepository repository, IMetadataReader reader, AppEventHub events, int workerCount = 0)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(events);
        _repository = repository;
        _reader = reader;
        _events = events;
        _workerCount = workerCount > 0 ? workerCount : Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
    }

    /// <summary>Hay un escaneo en curso o en cola.</summary>
    public bool IsScanning => Volatile.Read(ref _scanning) != 0;

    public LibraryScanProgress Progress
    {
        get
        {
            lock (_progressLock)
            {
                return _progress;
            }
        }
    }

    public async Task<Result<LibraryScanProgress>> ScanAsync(bool fullRescan, CancellationToken cancellationToken)
    {
        IReadOnlyList<LibraryFolder> all = await _repository.GetFoldersAsync(cancellationToken).ConfigureAwait(false);
        var enabled = new List<LibraryFolder>(all.Count);
        foreach (LibraryFolder folder in all)
        {
            if (folder.IsEnabled)
            {
                enabled.Add(folder);
            }
        }

        return await RunAsync(enabled, fullRescan, pruneMissing: true, cancellationToken).ConfigureAwait(false);
    }

    public Task<Result<LibraryScanProgress>> ScanFolderAsync(LibraryFolder folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return RunAsync([folder], fullRescan: false, pruneMissing: true, cancellationToken);
    }

    public void Cancel()
    {
        CancellationTokenSource? cts = Volatile.Read(ref _scanCts);
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // El escaneo terminó entre la lectura y la cancelación.
        }
    }

    private async Task<Result<LibraryScanProgress>> RunAsync(List<LibraryFolder> folders, bool fullRescan, bool pruneMissing, CancellationToken cancellationToken)
    {
        // Los escaneos se encolan: antes, añadir una carpeta mientras corría otro escaneo (p. ej. el
        // primero tras conceder el permiso en Android) devolvía «scan already running» y la carpeta se
        // quedaba sin escanear sin avisar.
        Interlocked.Increment(ref _scanning);
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Decrement(ref _scanning);
            return Result<LibraryScanProgress>.Fail(ErrorCode.Cancelled);
        }

        try
        {
            return await RunExclusiveAsync(folders, fullRescan, pruneMissing, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            Interlocked.Decrement(ref _scanning);
        }
    }

    private async Task<Result<LibraryScanProgress>> RunExclusiveAsync(List<LibraryFolder> folders, bool fullRescan, bool pruneMissing, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _scanCts, cts);
        var state = new ScanState(folders, fullRescan);
        long started = MonotonicClock.Now();
        try
        {
            SetProgress(state, LibraryScanPhase.Enumerating, force: true);
            Logger.Info(LogCategory.Storage, $"Scan started: {folders.Count} folders, full={fullRescan}");
            state.Signatures = await _repository.GetFileSignaturesAsync(cts.Token).ConfigureAwait(false);

            var paths = Channel.CreateBounded<ScanItem>(new BoundedChannelOptions(PathChannelCapacity)
            {
                SingleWriter = true,
                SingleReader = false,
                FullMode = BoundedChannelFullMode.Wait,
            });
            var tracks = Channel.CreateBounded<Track>(new BoundedChannelOptions(TrackChannelCapacity)
            {
                SingleWriter = false,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
            });

            Task producer = Task.Run(() => EnumerateAsync(state, paths.Writer, cts.Token), cts.Token);
            var workers = new Task[_workerCount];
            for (int i = 0; i < workers.Length; i++)
            {
                workers[i] = Task.Run(() => ReadMetadataAsync(state, paths.Reader, tracks.Writer, cts.Token), cts.Token);
            }

            Task writer = Task.Run(() => PersistAsync(state, tracks.Reader, cts.Token), cts.Token);

            try
            {
                await producer.ConfigureAwait(false);
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            finally
            {
                tracks.Writer.TryComplete();
            }

            await writer.ConfigureAwait(false);

            if (pruneMissing)
            {
                SetProgress(state, LibraryScanPhase.PruningMissing, force: true);
                await PruneAsync(state, cts.Token).ConfigureAwait(false);
            }

            DateTime now = DateTime.UtcNow;
            foreach (LibraryFolder folder in folders)
            {
                if (state.IsRootAccessible(folder.Id))
                {
                    await _repository.MarkFolderScannedAsync(folder.Id, now, cts.Token).ConfigureAwait(false);
                }
            }

            LibraryScanProgress final = SetProgress(state, LibraryScanPhase.Completed, force: true);
            _events.DeferredLibraryChanged.Enqueue(new LibraryChangedEvent(TrackId.None, LibraryChangeKind.Bulk));
            Logger.Info(LogCategory.Storage, $"Scan completed in {MonotonicClock.SecondsSince(started)}s: files={final.FilesDiscovered} added={final.TracksAdded} updated={final.TracksUpdated} removed={final.TracksRemoved} errors={final.Errors}");
            return Result<LibraryScanProgress>.Ok(final);
        }
        catch (OperationCanceledException)
        {
            LibraryScanProgress cancelled = SetProgress(state, LibraryScanPhase.Cancelled, force: true);
            _events.DeferredLibraryChanged.Enqueue(new LibraryChangedEvent(TrackId.None, LibraryChangeKind.Bulk));
            Logger.Info(LogCategory.Storage, $"Scan cancelled after {cancelled.FilesProcessed} files");
            return Result<LibraryScanProgress>.Fail(ErrorCode.Cancelled);
        }
        catch (Exception ex)
        {
            // Cualquier fallo (E/S, SQLite, canal cerrado) deja el escaneo en «Failed»: antes una excepción no
            // prevista se perdía en la tarea y la interfaz mostraba «Escaneando…» para siempre.
            cts.Cancel(); // libera a los lectores y al escritor que sigan en marcha
            SetProgress(state, LibraryScanPhase.Failed, force: true);
            _events.DeferredLibraryChanged.Enqueue(new LibraryChangedEvent(TrackId.None, LibraryChangeKind.Bulk));
            Logger.Error(LogCategory.Storage, $"Scan failed: {ex.GetType().Name}: {ex.Message}");
            return Result<LibraryScanProgress>.Fail(ex is IOException or UnauthorizedAccessException ? ErrorCode.IoError : ErrorCode.Unknown, ex.Message);
        }
        finally
        {
            Volatile.Write(ref _scanCts, null);
        }
    }

    private async Task EnumerateAsync(ScanState state, ChannelWriter<ScanItem> writer, CancellationToken ct)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                MatchType = MatchType.Simple,
                BufferSize = 16 * 1024,
            };
            var pending = new Stack<string>(64);
            foreach (LibraryFolder folder in state.Folders)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(folder.Path))
                {
                    Logger.Warning(LogCategory.Storage, $"Folder not accessible, skipped (tracks preserved): {folder.Path}");
                    continue;
                }

                state.MarkRootAccessible(folder);
                pending.Clear();
                pending.Push(folder.Path);
                while (pending.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    string directory = pending.Pop();
                    DirectoryInfo info;
                    try
                    {
                        info = new DirectoryInfo(directory);
                        if (File.Exists(Path.Join(directory, NoMediaFileName)))
                        {
                            continue;
                        }

                        if (folder.IsRecursive)
                        {
                            foreach (DirectoryInfo sub in info.EnumerateDirectories("*", options))
                            {
                                pending.Push(sub.FullName);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        state.AddError();
                        Logger.Warning(LogCategory.Storage, $"Cannot enumerate {directory}: {ex.Message}");
                        continue;
                    }

                    IEnumerator<FileInfo> files;
                    try
                    {
                        files = info.EnumerateFiles("*", options).GetEnumerator();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        state.AddError();
                        continue;
                    }

                    using (files)
                    {
                        while (true)
                        {
                            FileInfo file;
                            try
                            {
                                if (!files.MoveNext())
                                {
                                    break;
                                }

                                file = files.Current;
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                state.AddError();
                                break;
                            }

                            if (!AudioFormatSniffer.IsSupportedExtension(Path.GetExtension(file.Name.AsSpan())))
                            {
                                continue;
                            }

                            await ConsiderFileAsync(state, folder, file, writer, ct).ConfigureAwait(false);
                        }
                    }
                }
            }
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async ValueTask ConsiderFileAsync(ScanState state, LibraryFolder folder, FileInfo file, ChannelWriter<ScanItem> writer, CancellationToken ct)
    {
        string path = file.FullName;
        long size;
        long mtime;
        try
        {
            size = file.Length;
            mtime = file.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.AddError();
            return;
        }

        if (!state.MarkSeen(path))
        {
            return; // Ya visto (carpetas monitorizadas anidadas).
        }

        state.AddDiscovered();
        if (size < SafeFileProbe.MinimumAudioFileLength)
        {
            // Vacío o especial (una tubería con nombre mide 0): abrirlo podría bloquear al lector para siempre.
            state.AddError();
            state.AddProcessed();
            return;
        }

        TrackId existing = TrackId.None;
        if (state.Signatures is not null && state.Signatures.TryGetValue(path, out FileSignature signature))
        {
            existing = signature.Id;
            if (!state.FullRescan && signature.SizeBytes == size && signature.ModifiedUtcTicks == mtime && signature.FolderId == folder.Id)
            {
                state.AddProcessed();
                MaybePublish(state, LibraryScanPhase.Enumerating);
                return;
            }
        }

        await writer.WriteAsync(new ScanItem(path, size, mtime, folder.Id, folder.VolumeKind, existing), ct).ConfigureAwait(false);
        MaybePublish(state, LibraryScanPhase.ReadingMetadata);
    }

    private async Task ReadMetadataAsync(ScanState state, ChannelReader<ScanItem> reader, ChannelWriter<Track> writer, CancellationToken ct)
    {
        string? coverDirectory = null;
        bool coverInDirectory = false;
        await foreach (ScanItem item in reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            Result<MetadataReadResult> read;
            try
            {
                read = _reader.Read(item.Path, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Un fichero que rompe un parser no puede tumbar al lector: si caían todos, el enumerador se
                // quedaba esperando sitio en el canal y el escaneo no terminaba nunca.
                Logger.Warning(LogCategory.Storage, $"Metadata reader threw on {item.Path}: {ex.GetType().Name}");
                read = Result<MetadataReadResult>.Fail(ErrorCode.CorruptFile, ex.Message);
            }

            if (read.IsFailure || read.Value is null)
            {
                if (read.Error == ErrorCode.Cancelled)
                {
                    ct.ThrowIfCancellationRequested();
                }

                state.AddError();
                state.AddProcessed();
                Logger.Debug(LogCategory.Storage, $"Skipped unreadable file {item.Path}: {read.Error}");
                continue;
            }

            MetadataReadResult meta = read.Value;
            DateTime now = DateTime.UtcNow;

            // Sin carátula embebida vale la imagen de la carpeta (cover.jpg, folder.jpg…). El resultado se
            // recuerda por carpeta: un álbum entero comparte la misma respuesta (1.1.1).
            bool hasArtwork = meta.HasEmbeddedArtwork;
            if (!hasArtwork)
            {
                string? directory = Path.GetDirectoryName(item.Path);
                if (!string.Equals(directory, coverDirectory, StringComparison.Ordinal))
                {
                    coverDirectory = directory;
                    coverInDirectory = FolderArtwork.ExistsIn(directory);
                }

                hasArtwork = coverInDirectory;
            }

            var track = new Track
            {
                Id = item.ExistingId,
                Location = new StorageLocation(item.Path, null, 0, item.VolumeKind),
                Metadata = meta.Metadata,
                Audio = meta.Audio,
                ReplayGain = meta.ReplayGain,
                Artwork = hasArtwork ? new ArtworkKey(Fnv1a64.ArtworkKeyForFile(item.Path, item.ModifiedUtcTicks)) : ArtworkKey.None,
                FileSizeBytes = item.SizeBytes,
                FileModifiedUtc = new DateTime(item.ModifiedUtcTicks, DateTimeKind.Utc),
                DateAddedUtc = now,
                LyricsFilePath = FindLyricsFile(item.Path),
                FolderId = item.FolderId,
            };
            await writer.WriteAsync(track, ct).ConfigureAwait(false);
        }
    }

    private async Task PersistAsync(ScanState state, ChannelReader<Track> reader, CancellationToken ct)
    {
        var batch = new List<Track>(BatchSize);
        while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            while (batch.Count < BatchSize && reader.TryRead(out Track? track))
            {
                batch.Add(track);
            }

            if (batch.Count >= BatchSize || reader.Completion.IsCompleted || !reader.TryPeek(out _))
            {
                await FlushAsync(state, batch, ct).ConfigureAwait(false);
            }
        }

        await FlushAsync(state, batch, ct).ConfigureAwait(false);
    }

    private async ValueTask FlushAsync(ScanState state, List<Track> batch, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return;
        }

        int added = 0;
        foreach (Track t in batch)
        {
            if (!t.Id.IsValid)
            {
                added++;
            }
        }

        Result result = await _repository.UpsertTracksAsync(batch, ct).ConfigureAwait(false);
        if (result.IsFailure)
        {
            state.AddErrors(batch.Count);
            Logger.Error(LogCategory.Storage, $"Batch persist failed ({batch.Count} tracks): {result.Error}");
        }
        else
        {
            state.AddPersisted(added, batch.Count - added);
        }

        state.AddProcessed(batch.Count);
        batch.Clear();
        MaybePublish(state, LibraryScanPhase.Persisting);
    }

    private async Task PruneAsync(ScanState state, CancellationToken ct)
    {
        if (state.Signatures is null || state.Signatures.Count == 0)
        {
            return;
        }

        var missing = new List<TrackId>(64);
        foreach (KeyValuePair<string, FileSignature> pair in state.Signatures)
        {
            if (state.IsSeen(pair.Key) || !state.IsCoveredByAccessibleRoot(pair.Value.FolderId))
            {
                continue;
            }

            // Doble comprobación: el fichero puede estar en una subcarpeta excluida por .nomedia
            // o haber sido omitido por un error transitorio; solo se elimina si realmente no existe.
            if (!File.Exists(pair.Key) || File.Exists(Path.Join(Path.GetDirectoryName(pair.Key), NoMediaFileName)))
            {
                missing.Add(pair.Value.Id);
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        Result result = await _repository.RemoveTracksAsync(missing.ToArray(), ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            state.AddRemoved(missing.Count);
        }
        else
        {
            state.AddErrors(missing.Count);
        }
    }

    /// <summary>Busca una letra sincronizada <c>.lrc</c> con el mismo nombre base.</summary>
    private static string? FindLyricsFile(string audioPath)
    {
        string lrc = Path.ChangeExtension(audioPath, ".lrc");
        return File.Exists(lrc) ? lrc : null;
    }

    private void MaybePublish(ScanState state, LibraryScanPhase phase)
    {
        long now = MonotonicClock.Now();
        long last = Interlocked.Read(ref _lastPublish);
        if (MonotonicClock.ToSeconds(now - last) < ProgressIntervalSeconds || Interlocked.CompareExchange(ref _lastPublish, now, last) != last)
        {
            return;
        }

        SetProgress(state, phase, force: false);
    }

    private LibraryScanProgress SetProgress(ScanState state, LibraryScanPhase phase, bool force)
    {
        LibraryScanProgress snapshot = state.Snapshot(phase);
        lock (_progressLock)
        {
            _progress = snapshot;
        }

        if (force)
        {
            Interlocked.Exchange(ref _lastPublish, MonotonicClock.Now());
        }

        _events.DeferredScanProgress.Enqueue(new LibraryScanProgressEvent(snapshot));
        return snapshot;
    }

    private readonly record struct ScanItem(string Path, long SizeBytes, long ModifiedUtcTicks, LibraryFolderId FolderId, StorageVolumeKind VolumeKind, TrackId ExistingId);

    /// <summary>Estado compartido de un escaneo (contadores atómicos).</summary>
    private sealed class ScanState(IReadOnlyList<LibraryFolder> folders, bool fullRescan)
    {
        private readonly HashSet<string> _seen = new(PathUtils.PathComparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<long> _accessibleRoots = [];
        private int _discovered;
        private int _processed;
        private int _added;
        private int _updated;
        private int _removed;
        private int _errors;

        public IReadOnlyList<LibraryFolder> Folders { get; } = folders;

        public bool FullRescan { get; } = fullRescan;

        public IReadOnlyDictionary<string, FileSignature>? Signatures { get; set; }

        // _seen y _accessibleRoots solo se modifican desde el enumerador; se leen tras completarlo.
        public bool MarkSeen(string path) => _seen.Add(path);

        public bool IsSeen(string path) => _seen.Contains(path);

        public void MarkRootAccessible(LibraryFolder folder) => _accessibleRoots.Add(folder.Id.Value);

        public bool IsRootAccessible(LibraryFolderId id) => _accessibleRoots.Contains(id.Value);

        /// <summary>Solo se podan pistas de carpetas escaneadas en esta pasada y con raíz accesible.</summary>
        public bool IsCoveredByAccessibleRoot(LibraryFolderId id) => _accessibleRoots.Contains(id.Value);

        public void AddDiscovered() => Interlocked.Increment(ref _discovered);

        public void AddProcessed(int count = 1) => Interlocked.Add(ref _processed, count);

        public void AddError() => Interlocked.Increment(ref _errors);

        public void AddErrors(int count) => Interlocked.Add(ref _errors, count);

        public void AddRemoved(int count) => Interlocked.Add(ref _removed, count);

        public void AddPersisted(int added, int updated)
        {
            Interlocked.Add(ref _added, added);
            Interlocked.Add(ref _updated, updated);
        }

        public LibraryScanProgress Snapshot(LibraryScanPhase phase) => new(
            phase,
            Volatile.Read(ref _discovered),
            Volatile.Read(ref _processed),
            Volatile.Read(ref _added),
            Volatile.Read(ref _updated),
            Volatile.Read(ref _removed),
            Volatile.Read(ref _errors));
    }
}
