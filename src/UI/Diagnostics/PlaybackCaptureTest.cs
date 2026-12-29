using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using MonshouNoMusic.App;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.UI.Diagnostics;

/// <summary>
/// Graba lo que sale del mezclador mientras la app reproduce su biblioteca por orden de pista.
/// <c>tests/Differential/playback.py</c> prepara la música, lanza esta escena y compara la grabación con el
/// original. Argumentos tras <c>--</c>: ruta de salida (float32 estéreo) y segundos de fundido.
/// </summary>
public partial class PlaybackCaptureTest : Node, IEventListener<TrackChangedEvent>
{
    private const double TimeoutSeconds = 120;

    private readonly AudioEffectCapture _capture = new() { BufferLength = 10 };
    private FileStream? _output;
    private IAudioEngine? _engine;
    private double _elapsed;
    private long _frames;
    private int _started;
    private double _stopped;
    private bool _finished;

    public override void _Ready() => _ = SetupAsync();

    private async Task SetupAsync()
    {
        AppBootstrap app = AppBootstrap.Instance ?? throw new InvalidOperationException("AppBootstrap no cargado");
        await app.Startup.ConfigureAwait(false);
        var scanner = app.Services.Get<ILibraryScanner>();
        for (int i = 0; i < 300 && (scanner.IsScanning || scanner.Progress.Phase is LibraryScanPhase.Idle); i++)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }

        CallDeferred(MethodName.Start);
    }

    private async void Start()
    {
        string[] args = OS.GetCmdlineUserArgs();
        AppBootstrap app = AppBootstrap.Instance!;
        var repo = app.Services.Get<ILibraryRepository>();
        var ids = new TrackId[64];
        int n = await repo.QueryTrackIdsAsync(TrackQuery.All with { SortBy = TrackField.TrackNumber }, 0, ids, default);
        if (args.Length < 2 || n == 0)
        {
            Logger.Error(LogCategory.General, $"CAPTURA FALLO: {args.Length} argumentos, {n} pistas");
            Logger.Flush();
            GetTree().Quit(1);
            return;
        }

        _output = File.Create(args[0]);
        AudioServer.AddBusEffect(AudioServer.GetBusIndex("Master"), _capture);
        app.Events.TrackChanged.Subscribe(this);
        _engine = app.Services.Get<IAudioEngine>();
        _engine.ApplySettings(new AudioSettings
        {
            ReplayGainMode = ReplayGainMode.Off,
            CrossfadeSeconds = float.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture),
        });
        Logger.Info(LogCategory.General, $"CAPTURA: mezcla a {AudioServer.GetMixRate()} Hz, {n} pistas");
        app.Services.Get<IPlaybackController>().PlayQueue(ids.AsSpan(0, n), 0);
    }

    public void OnEvent(in TrackChangedEvent e)
    {
        _started++;
        Logger.Info(LogCategory.General, $"CAPTURA: pista {e.QueueIndex} en el fotograma {_frames}, automática={e.IsAutomaticTransition}");
    }

    public override void _Process(double delta)
    {
        if (_engine is null || _output is null)
        {
            return;
        }

        int available = _capture.GetFramesAvailable();
        if (available > 0)
        {
            _output.Write(MemoryMarshal.AsBytes<Vector2>(_capture.GetBuffer(available)));
            _frames += available;
        }

        _elapsed += delta;
        _stopped = _started > 0 && _engine.State == PlaybackState.Stopped ? _stopped + delta : 0;
        if (!_finished && (_stopped > 1.5 || _elapsed > TimeoutSeconds))
        {
            _finished = true;
            bool ok = _elapsed <= TimeoutSeconds && _capture.GetDiscardedFrames() == 0;
            Logger.Info(LogCategory.General, $"CAPTURA {(ok ? "OK" : "FALLO")}: {_frames} fotogramas, {_capture.GetDiscardedFrames()} descartados, {_started} pistas");
            Logger.Flush();
            _output.Dispose();
            _output = null;
            GetTree().Quit(ok ? 0 : 1);
        }
    }
}
