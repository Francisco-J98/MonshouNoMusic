using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using MonshouNoMusic.App;
using MonshouNoMusic.Audio.Engine;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.UI.Diagnostics;

/// <summary>
/// Prueba de humo de extremo a extremo (sin UI) para validar la Fase 2 en cualquier PC:
/// <c>godot --headless res://scenes/Diagnostics/AudioSmokeTest.tscn</c>.
/// Espera al arranque (BD + escaneo), lista la biblioteca, extrae carátulas, reproduce toda la
/// biblioteca saltando al final de cada pista para forzar transiciones gapless/crossfade y
/// termina con código 0 (OK) o 1 (fallo). Útil también en CI.
/// </summary>
public partial class AudioSmokeTest : Node, IEventListener<TrackChangedEvent>
{
    private const double TimeoutSeconds = 90;
    private const int MaxTracks = 64;

    private readonly List<TrackId> _started = [];
    private readonly HashSet<long> _seekedTracks = [];
    private Track?[] _tracks = [];
    private double _elapsed;
    private double _logTimer;
    private bool _playing;
    private bool _finished;
    private int _failures;
    private int _gen0AtStart;
    private long _allocatedAtStart;

    public override void _Ready()
    {
        Logger.Info(LogCategory.General, "SMOKE: inicio");
        _ = RunSetupAsync();
    }

    private async Task RunSetupAsync()
    {
        AppBootstrap app = AppBootstrap.Instance ?? throw new InvalidOperationException("AppBootstrap no cargado");
        await app.Startup.ConfigureAwait(false);
        await WaitForScanAsync(app).ConfigureAwait(false);

        var repo = app.Services.Get<ILibraryRepository>();
        var reader = app.Services.Get<IMetadataReader>();
        int count = await repo.CountTracksAsync(TrackQuery.All, default).ConfigureAwait(false);
        var ids = new TrackId[Math.Min(count, MaxTracks)];
        var query = TrackQuery.All with { SortBy = TrackField.TrackNumber };
        int n = await repo.QueryTrackIdsAsync(query, 0, ids, default).ConfigureAwait(false);
        _tracks = new Track?[n];
        await repo.GetTracksAsync(ids.AsMemory(0, n), _tracks, default).ConfigureAwait(false);
        Logger.Info(LogCategory.General, $"SMOKE: biblioteca con {count} pistas");
        foreach (Track? t in _tracks)
        {
            if (t is null)
            {
                Fail("pista nula");
                continue;
            }

            Logger.Info(LogCategory.General, $"SMOKE: [{t.Metadata.TrackNumber}] {t.DisplayTitle} · {t.Metadata.Artist} · {t.Audio.Format} {t.Audio.SampleRate}Hz {t.Audio.Channels}ch {t.Audio.Duration.TotalSeconds:F2}s · RG={t.ReplayGain.TrackGainDb} · art={t.Artwork.IsValid}");
            if (t.Artwork.IsValid)
            {
                var art = reader.ReadArtwork(t.Location.FilePath, default);
                if (art.TryGetValue(out ArtworkData data))
                {
                    Logger.Info(LogCategory.General, $"SMOKE:   carátula {data.MimeType} {data.Width}x{data.Height} {data.Length} bytes");
                    System.Buffers.ArrayPool<byte>.Shared.Return(data.Buffer);
                }
                else
                {
                    Fail("carátula ilegible: " + art.Error.ToString());
                }
            }
        }

        if (n == 0)
        {
            Fail("biblioteca vacía (añade música a la carpeta Música del usuario)");
            CallDeferred(MethodName.Finish);
            return;
        }

        CallDeferred(MethodName.StartPlayback, n);
    }

    private static async Task WaitForScanAsync(AppBootstrap app)
    {
        var scanner = app.Services.Get<ILibraryScanner>();
        for (int i = 0; i < 300 && (scanner.IsScanning || scanner.Progress.Phase is LibraryScanPhase.Idle); i++)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }

        Logger.Info(LogCategory.General, $"SMOKE: escaneo {scanner.Progress.Phase} descubiertos={scanner.Progress.FilesDiscovered} errores={scanner.Progress.Errors}");
    }

    private void StartPlayback(int count)
    {
        AppBootstrap app = AppBootstrap.Instance!;
        app.Events.TrackChanged.Subscribe(this);
        var ids = new TrackId[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = _tracks[i]!.Id;
        }

        app.Services.Get<PlaybackController>().PlayQueue(ids, 0);
        _playing = true;
        _gen0AtStart = GC.CollectionCount(0);
        _allocatedAtStart = GC.GetTotalAllocatedBytes(precise: false);
    }

    public void OnEvent(in TrackChangedEvent e)
    {
        _started.Add(e.Current);
        Logger.Info(LogCategory.General, $"SMOKE: pista iniciada id={e.Current.Value} índice={e.QueueIndex} automática={e.IsAutomaticTransition}");
    }

    public override void _Process(double delta)
    {
        if (_finished)
        {
            return;
        }

        _elapsed += delta;
        if (_elapsed > TimeoutSeconds)
        {
            Fail("timeout");
            Finish();
            return;
        }

        if (!_playing)
        {
            return;
        }

        IAudioEngine engine = AppBootstrap.Instance!.Services.Get<IAudioEngine>();
        PlaybackSnapshot s = engine.Snapshot;
        _logTimer += delta;
        if (_logTimer >= 0.5)
        {
            _logTimer = 0;
            Logger.Info(LogCategory.General, $"SMOKE: estado={s.State} pista={s.CurrentTrack.Value} pos={s.PositionSeconds:F2}/{s.DurationSeconds:F2}");
        }

        // Salta cerca del final de cada pista una vez para probar transiciones sin esperar.
        if (s.State == PlaybackState.Playing && s.DurationSeconds > 3 && s.PositionSeconds > 0.8 && _seekedTracks.Add(s.CurrentTrack.Value))
        {
            engine.Seek(s.DurationSeconds - 1.5);
        }

        if (_skipPhase > 0)
        {
            UpdateSkipPhase(s, delta);
            return;
        }

        if (s.State == PlaybackState.Stopped && _started.Count > 0 && _elapsed > 2)
        {
            if (_started.Count < _tracks.Length)
            {
                Fail($"solo se iniciaron {_started.Count} de {_tracks.Length} pistas");
            }

            if (_tracks.Length < 3)
            {
                Finish();
                return;
            }

            // 1.0.5: saltos manuales con fundido (siguiente, y otro salto en plena transición).
            _skipPhase = 1;
            _skipTimer = 0;
            var ids = new TrackId[_tracks.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = _tracks[i]!.Id;
            }

            AppBootstrap.Instance!.Services.Get<PlaybackController>().PlayQueue(ids, 0);
        }
    }

    private int _skipPhase;
    private double _skipTimer;
    private TrackId _skipFrom;

    private void UpdateSkipPhase(PlaybackSnapshot s, double delta)
    {
        PlaybackController controller = AppBootstrap.Instance!.Services.Get<PlaybackController>();
        _skipTimer += delta;
        if (_skipTimer > 8)
        {
            Fail($"saltos manuales: sin progreso en la fase {_skipPhase}");
            Finish();
            return;
        }

        switch (_skipPhase)
        {
            case 1 when s.State == PlaybackState.Playing && s.PositionSeconds > 0.5:
                _skipFrom = s.CurrentTrack;
                controller.Next();
                _skipPhase = 2;
                _skipTimer = 0;
                break;
            case 2 when s.State == PlaybackState.Playing && s.CurrentTrack != _skipFrom && s.PositionSeconds > 0.05:
                Logger.Info(LogCategory.General, $"SMOKE: salto manual {_skipFrom.Value} → {s.CurrentTrack.Value} con fundido");
                _skipFrom = s.CurrentTrack;
                controller.Next(); // salto inmediato, con la pista anterior aún desvaneciéndose
                controller.Previous();
                _skipPhase = 3;
                _skipTimer = 0;
                break;
            case 3 when s.State == PlaybackState.Playing && s.PositionSeconds > 0.3:
                Logger.Info(LogCategory.General, $"SMOKE: saltos encadenados OK (suena {s.CurrentTrack.Value})");
                controller.Pause();
                _skipPhase = 4;
                _skipTimer = 0;
                break;
            case 4 when s.State == PlaybackState.Paused:
                // 1.0.7: ráfaga de «Siguiente»/«Anterior» como al pulsar el botón muchas veces seguidas
                // (antes cerraba la app en el móvil). Varias pulsaciones caen en el mismo frame.
                controller.Resume();
                _burstLeft = 40;
                _burstRandom = new Random(7);
                _skipPhase = 5;
                _skipTimer = 0;
                break;
            case 5:
                if (_burstLeft > 0)
                {
                    _skipTimer = 0;
                    int presses = _burstRandom!.Next(1, 4);
                    for (int i = 0; i < presses && _burstLeft > 0; i++, _burstLeft--)
                    {
                        if (_burstRandom.Next(5) == 0)
                        {
                            controller.Previous();
                        }
                        else
                        {
                            controller.Next();
                        }
                    }

                    break;
                }

                if (s.State == PlaybackState.Playing && s.PositionSeconds > 0.3)
                {
                    TrackId expected = controller.Queue.Current;
                    if (s.CurrentTrack != expected)
                    {
                        Fail($"ráfaga: suena {s.CurrentTrack.Value} pero la cola está en {expected.Value}");
                    }
                    else
                    {
                        Logger.Info(LogCategory.General, $"SMOKE: ráfaga de 40 saltos OK (suena {s.CurrentTrack.Value})");
                    }

                    controller.Pause();
                    _skipPhase = 6;
                    _skipTimer = 0;
                }

                break;
            case 6 when s.State == PlaybackState.Paused:
                Finish();
                break;
        }
    }

    private int _burstLeft;
    private Random? _burstRandom;

    private void Fail(string reason)
    {
        _failures++;
        Logger.Error(LogCategory.General, $"SMOKE FALLO: {reason}");
    }

    private void Finish()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        AppBootstrap.Instance?.Events.TrackChanged.Unsubscribe(this);
        if (_playing)
        {
            long allocatedKb = (GC.GetTotalAllocatedBytes(precise: false) - _allocatedAtStart) / 1024;
            Logger.Info(LogCategory.General, $"SMOKE: GC gen0 durante la reproducción={GC.CollectionCount(0) - _gen0AtStart}, asignado total (todos los hilos, incl. carga de pistas y logs)={allocatedKb} KB");
        }

        Logger.Info(LogCategory.General, _failures == 0 ? $"SMOKE OK ({_started.Count} pistas reproducidas)" : $"SMOKE FALLÓ ({_failures} errores)");
        Logger.Flush();
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }
}
