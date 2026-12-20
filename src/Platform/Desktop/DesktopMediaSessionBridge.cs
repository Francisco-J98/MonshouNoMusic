using System;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Platform.Desktop.Linux;
using MonshouNoMusic.Platform.Desktop.Windows;

namespace MonshouNoMusic.Platform.Desktop;

/// <summary>
/// <see cref="IMediaSessionBridge"/> de escritorio:
/// <list type="bullet">
/// <item>Windows: teclas multimedia globales (<see cref="WindowsMediaHotkeys"/>) + bandeja (<c>StatusIndicator</c>).</item>
/// <item>Linux: MPRIS 2 (<see cref="MprisServer"/>), que el escritorio usa para teclas multimedia, applets y pantalla de bloqueo.</item>
/// <item>macOS: teclas con la ventana enfocada + bandeja de menú. Las teclas globales en macOS exigen
/// MPRemoteCommandCenter (Objective-C), fuera del alcance de C# puro; ver docs/FASE_2.</item>
/// </list>
/// Las actualizaciones llegan desde el hilo del motor de audio; lo que toca nodos se pasa al hilo principal.
/// </summary>
public sealed class DesktopMediaSessionBridge : IMediaSessionBridge
{
    private readonly AppEventHub _events;
    private readonly IMainThreadDispatcher _dispatcher;
    private readonly DesktopMediaNode _node;
    private readonly Action<float>? _volumeSink;
    private WindowsMediaHotkeys? _hotkeys;
    private MprisServer? _mpris;
    private bool _activated;
    private string _tooltip = "Monshou No Music";

    public DesktopMediaSessionBridge(AppEventHub events, IMainThreadDispatcher dispatcher, DesktopMediaNode node, Action<float>? volumeSink)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _node = node ?? throw new ArgumentNullException(nameof(node));
        _volumeSink = volumeSink;
    }

    public bool IsAvailable => true;

    /// <summary>Arranca las integraciones globales (se llama una vez al iniciar la app).</summary>
    public void Start()
    {
        int globalMask = 0;
        if (OperatingSystem.IsWindows())
        {
            _hotkeys = new WindowsMediaHotkeys();
            _hotkeys.CommandReceived += OnBackgroundCommand;
            _hotkeys.Start();
            globalMask = _hotkeys.RegisteredMask;
        }
        else if (OperatingSystem.IsLinux())
        {
            _mpris = new MprisServer();
            _mpris.CommandReceived += (command, argument) =>
                _events.DeferredMediaCommands.Enqueue(new MediaCommandEvent(command, MediaCommandSource.DesktopMediaKey, argument));
            _mpris.RaiseRequested += () => _dispatcher.Post(DesktopMediaNode.ShowMainWindow);
            _mpris.QuitRequested += () => _dispatcher.Post(static node => node.GetTree().Quit(), _node);
            _mpris.VolumeRequested += volume => _volumeSink?.Invoke((float)volume);
            _ = StartMprisAsync(_mpris);
        }

        _node.Configure(_events, globalMask);
    }

    private static async System.Threading.Tasks.Task StartMprisAsync(MprisServer server)
    {
        bool ok = await server.StartAsync().ConfigureAwait(false);
        if (!ok)
        {
            Logger.Info(LogCategory.Platform, $"Linux media keys limited to focused window (no MPRIS)");
        }
    }

    private void OnBackgroundCommand(MediaCommand command) =>
        _events.DeferredMediaCommands.Enqueue(new MediaCommandEvent(command, MediaCommandSource.DesktopMediaKey, 0));

    public void Activate() => _activated = true;

    public void Deactivate() => _activated = false;

    public void UpdateNowPlaying(Track track, ReadOnlySpan<byte> artworkPng)
    {
        ArgumentNullException.ThrowIfNull(track);
        string title = track.DisplayTitle;
        string artist = track.Metadata.Artist.Length > 0 ? track.Metadata.Artist : track.Metadata.EffectiveAlbumArtist;
        _mpris?.UpdateMetadata(title, artist, track.Metadata.Album, track.Audio.Duration.TotalSeconds);
        _tooltip = artist.Length > 0 ? artist + " — " + title : title;
        _dispatcher.Post(static state => state.Node.SetTooltip(state.Text), (Node: _node, Text: _tooltip));
    }

    public void UpdatePlaybackState(PlaybackState state, double positionSeconds, double durationSeconds, float speed)
    {
        _mpris?.UpdatePlayback(state, positionSeconds);
        if (state == PlaybackState.Stopped && _activated)
        {
            _dispatcher.Post(static node => node.SetTooltip("Monshou No Music"), _node);
        }
    }

    public bool RequestAudioFocus() => true;

    public void AbandonAudioFocus()
    {
        // Desktop no tiene foco de audio del sistema.
    }

    public void Poll()
    {
        // Comandos de hilos de fondo llegan por DeferredMediaCommands (drenado en AppBootstrap._Process).
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            _hotkeys?.Dispose();
        }

        _hotkeys = null;
        _mpris?.Dispose();
        _mpris = null;
    }
}
