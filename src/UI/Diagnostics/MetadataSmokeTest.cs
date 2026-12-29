using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using MonshouNoMusic.App;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.UI.Diagnostics;

/// <summary>
/// Prueba de humo de la Fase 3 dentro del motor (las piezas que dependen de Godot):
/// <c>godot --headless res://scenes/Diagnostics/MetadataSmokeTest.tscn</c>.
/// <list type="number">
/// <item>Editor/recortador: carga la carátula de una pista, rota, voltea, hace zoom y exporta JPEG.</item>
/// <item>Escritura de tags + carátula sobre una COPIA temporal de cada pista (nunca toca la biblioteca).</item>
/// <item>Caché LRU: pide carátulas, espera <see cref="ArtworkLoadedEvent"/>, comprueba texturas y que
/// <c>TryGet</c> no asigne memoria (Zero-GC).</item>
/// <item>Playlists: crea una inteligente y una manual, y exporta .m3u8.</item>
/// </list>
/// Termina con código 0 (OK) o 1 (fallo).
/// </summary>
public partial class MetadataSmokeTest : Node, IEventListener<ArtworkLoadedEvent>
{
    private const double TimeoutSeconds = 60;
    private const int ThumbSize = 256;

    private int _failures;
    private double _elapsed;
    private bool _finished;
    private int _artworkRequested;
    private int _artworkLoaded;
    private ArtworkKey _probeKey;
    private bool _setupDone;
    private string _scratch = string.Empty;

    public override void _Ready()
    {
        Logger.Info(LogCategory.General, "SMOKE3: inicio");
        AppBootstrap.Instance!.Events.ArtworkLoaded.Subscribe(this);
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            AppBootstrap app = AppBootstrap.Instance ?? throw new InvalidOperationException("AppBootstrap no cargado");
            await app.Startup.ConfigureAwait(false);
            var scanner = app.Services.Get<ILibraryScanner>();
            for (int i = 0; i < 300 && scanner.IsScanning; i++)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }

            var repo = app.Services.Get<ILibraryRepository>();
            var reader = app.Services.Get<IMetadataReader>();
            var writer = app.Services.Get<IMetadataWriter>();
            int count = await repo.CountTracksAsync(TrackQuery.All, default).ConfigureAwait(false);
            var ids = new TrackId[Math.Min(count, 32)];
            int n = await repo.QueryTrackIdsAsync(TrackQuery.All, 0, ids, default).ConfigureAwait(false);
            var tracks = new Track?[n];
            await repo.GetTracksAsync(ids.AsMemory(0, n), tracks, default).ConfigureAwait(false);
            Logger.Info(LogCategory.General, $"SMOKE3: {count} pistas en la biblioteca");
            if (n == 0)
            {
                Fail("biblioteca vacía (copia música de prueba en ~/Music)");
                _setupDone = true;
                return;
            }

            // ---- 1. Editor de carátulas
            ArtworkEdit edit = default;
            foreach (Track? t in tracks)
            {
                if (t is null || !t.Artwork.IsValid)
                {
                    continue;
                }

                Result<ArtworkData> art = reader.ReadArtwork(t.Location.FilePath, default);
                if (!art.IsSuccess)
                {
                    continue;
                }

                using IArtworkEditor<ImageTexture> editor = AppBootstrap.Instance!.Services.Get<IArtworkEditorFactory<ImageTexture>>().Create();
                Result loaded = editor.Load(art.Value.Bytes);
                System.Buffers.ArrayPool<byte>.Shared.Return(art.Value.Buffer);
                if (loaded.IsFailure)
                {
                    Fail("editor: carga " + loaded.Error.ToString());
                    break;
                }

                int w = editor.SourceWidth;
                int h = editor.SourceHeight;
                editor.RotateClockwise();
                editor.FlipHorizontal();
                editor.ZoomCrop(1.5f, 0.3f, 0.7f);
                editor.RotateCounterClockwise();
                Result<ArtworkEdit> exported = editor.Export(512);
                if (exported.IsFailure || exported.Value.Width != exported.Value.Height || exported.Value.Data.Length == 0)
                {
                    Fail("editor: exportación");
                }
                else
                {
                    edit = exported.Value;
                    Logger.Info(LogCategory.General, $"SMOKE3: editor {w}x{h} -> {edit.MimeType} {edit.Width}x{edit.Height} ({edit.Data.Length} bytes)");
                }

                break;
            }

            // ---- 2. Escritura de tags sobre copias
            _scratch = Path.Join(Path.GetTempPath(), "monshou_smoke3_" + System.Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(_scratch);
            foreach (Track? t in tracks)
            {
                if (t is null || !writer.CanWrite(t.Audio.Format))
                {
                    continue;
                }

                string copy = Path.Join(_scratch, Path.GetFileName(t.Location.FilePath));
                File.Copy(t.Location.FilePath, copy, overwrite: true);
                Track temp = t with { Id = TrackId.None, Location = StorageLocation.FromPath(copy) };
                TrackMetadata meta = t.Metadata with { Title = "Smoke ✓ " + t.DisplayTitle, Album = "Monshou Smoke", Year = 2026 };
                ArtworkEdit artEdit = edit.Kind == ArtworkEditKind.Replace ? edit : ArtworkEdit.Keep;
                Result<TagWriteOutcome> written = await writer.WriteAsync(temp, new TagEdit(meta, artEdit), default).ConfigureAwait(false);
                Result<MetadataReadResult> reread = reader.Read(copy, default);
                bool ok = written.IsSuccess && reread.IsSuccess && reread.Value!.Metadata.Title == meta.Title &&
                          reread.Value.Metadata.Album == "Monshou Smoke" && (artEdit.IsKeep || reread.Value.HasEmbeddedArtwork);
                Logger.Info(LogCategory.General, $"SMOKE3: tags {t.Audio.Format} -> {(ok ? "OK" : "FALLO " + written.Error.ToString() + " " + written.Detail)}");
                if (!ok)
                {
                    Fail("tags " + t.Audio.Format.ToString());
                }
            }

            // ---- 4. Playlists
            var playlists = app.Services.Get<IPlaylistRepository>();
            var interop = app.Services.Get<IPlaylistInterop>();
            Result<Playlist> smart = await playlists.CreateAsync("Smoke inteligente", PlaylistKind.Smart,
                new SmartPlaylistDefinition { Rules = [new SmartPlaylistRule(TrackField.Duration, SmartRuleOperator.GreaterThan, "1")] }, default).ConfigureAwait(false);
            Result<Playlist> manual = await playlists.CreateAsync("Smoke manual", PlaylistKind.Manual, null, default).ConfigureAwait(false);
            if (smart.IsFailure || manual.IsFailure)
            {
                Fail("playlists: crear");
            }
            else
            {
                await playlists.AddTracksAsync(manual.Value!.Id, ids.AsMemory(0, n), 0, default).ConfigureAwait(false);
                Result<int> exported = await interop.ExportM3u8Async(manual.Value.Id, Path.Join(_scratch, "smoke.m3u8"), true, default).ConfigureAwait(false);
                Logger.Info(LogCategory.General, $"SMOKE3: playlists inteligente={smart.Value!.TrackCount} manual={await playlists.CountTracksAsync(manual.Value.Id, default).ConfigureAwait(false)} m3u8={exported.Value}");
                if (exported.IsFailure || exported.Value != n)
                {
                    Fail("playlists: exportación");
                }

                await playlists.DeleteAsync(smart.Value.Id, default).ConfigureAwait(false);
                await playlists.DeleteAsync(manual.Value.Id, default).ConfigureAwait(false);
            }

            // ---- 3. Caché de carátulas (las peticiones se hacen en el hilo principal)
            _pendingTracks = tracks;
            CallDeferred(MethodName.RequestArtwork, n);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail(ex.Message);
            _setupDone = true;
        }
    }

    private Track?[] _pendingTracks = [];

    private void RequestArtwork(int count)
    {
        var cache = AppBootstrap.Instance!.Services.Get<IArtworkCache<ImageTexture>>();
        for (int i = 0; i < count && i < _pendingTracks.Length; i++)
        {
            Track? t = _pendingTracks[i];
            if (t is null || !t.Artwork.IsValid)
            {
                continue;
            }

            _probeKey = t.Artwork;
            _artworkRequested++;
            cache.Request(t.Artwork, t.Id, ThumbSize);
        }

        Logger.Info(LogCategory.General, $"SMOKE3: {_artworkRequested} carátulas solicitadas");
        _setupDone = true;
    }

    public void OnEvent(in ArtworkLoadedEvent e)
    {
        _artworkLoaded++;
        if (!e.Success)
        {
            Fail("caché: carátula no cargada");
        }
    }

    public override void _Process(double delta)
    {
        if (_finished)
        {
            return;
        }

        _elapsed += delta;
        bool cacheDone = _setupDone && _artworkLoaded >= _artworkRequested;
        if (cacheDone && _artworkRequested > 0 && _probeKey.IsValid)
        {
            var cache = AppBootstrap.Instance!.Services.Get<IArtworkCache<ImageTexture>>();
            if (!cache.TryGet(_probeKey, ThumbSize, out ImageTexture? texture) || texture is null)
            {
                Fail("caché: TryGet tras cargar");
            }
            else
            {
                Logger.Info(LogCategory.General, $"SMOKE3: textura en caché {texture.GetWidth()}x{texture.GetHeight()} · entradas={cache.Count}");
                long before = GC.GetAllocatedBytesForCurrentThread();
                int hits = 0;
                for (int i = 0; i < 100_000; i++)
                {
                    if (cache.TryGet(_probeKey, ThumbSize, out _))
                    {
                        hits++;
                    }
                }

                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Logger.Info(LogCategory.General, $"SMOKE3: 100k TryGet -> {hits} aciertos, {allocated} bytes asignados");
                if (allocated != 0)
                {
                    Fail("caché: TryGet asigna memoria");
                }
            }

            Finish();
        }
        else if (cacheDone && _artworkRequested == 0)
        {
            Logger.Warning(LogCategory.General, "SMOKE3: ninguna pista con carátula; caché no probada");
            Finish();
        }
        else if (_elapsed > TimeoutSeconds)
        {
            Fail("timeout");
            Finish();
        }
    }

    private void Finish()
    {
        _finished = true;
        AppBootstrap.Instance!.Events.ArtworkLoaded.Unsubscribe(this);
        try
        {
            if (_scratch.Length > 0 && Directory.Exists(_scratch))
            {
                Directory.Delete(_scratch, recursive: true);
            }
        }
        catch (IOException)
        {
            // Limpieza de mejor esfuerzo.
        }

        Logger.Info(LogCategory.General, _failures == 0 ? "SMOKE3: OK" : $"SMOKE3: {_failures} FALLOS");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private void Fail(string reason)
    {
        _failures++;
        Logger.Error(LogCategory.General, "SMOKE3 FALLO: " + reason);
    }
}
