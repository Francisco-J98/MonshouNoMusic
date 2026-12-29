using System;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Services;

namespace MonshouNoMusic.Platform.Desktop;

/// <summary>
/// Nodo de integración desktop (hijo del autoload):
/// <list type="bullet">
/// <item>Teclas multimedia con la ventana enfocada (<c>Key.Mediaplay/Medianext/…</c>), en todas las plataformas.</item>
/// <item>Icono de bandeja del sistema con <see cref="StatusIndicator"/> + <see cref="PopupMenu"/>
/// donde el <see cref="DisplayServer"/> lo soporta (Windows y macOS en Godot 4.8).</item>
/// </list>
/// </summary>
public partial class DesktopMediaNode : Node
{
    private const int ItemPlayPause = 1;
    private const int ItemNext = 2;
    private const int ItemPrevious = 3;
    private const int ItemShow = 4;
    private const int ItemQuit = 5;

    private AppEventHub? _events;
    private StatusIndicator? _indicator;
    private PopupMenu? _menu;
    private int _globalKeyMask;

    /// <summary>Indica si el icono de bandeja está activo.</summary>
    public bool HasTrayIcon => _indicator is not null;

    /// <summary>Configura el nodo. <paramref name="globalKeyMask"/>: teclas ya capturadas globalmente (bits Next, Prev, Stop, PlayPause).</summary>
    public void Configure(AppEventHub events, int globalKeyMask)
    {
        _events = events;
        _globalKeyMask = globalKeyMask;
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        if (!DisplayServer.HasFeature(DisplayServer.Feature.StatusIndicator))
        {
            return;
        }

        _menu = new PopupMenu { Name = "TrayMenu" };
        _menu.AddItem("Reproducir / Pausar", ItemPlayPause);
        _menu.AddItem("Siguiente", ItemNext);
        _menu.AddItem("Anterior", ItemPrevious);
        _menu.AddSeparator();
        _menu.AddItem("Mostrar ventana", ItemShow);
        _menu.AddItem("Salir", ItemQuit);
        _menu.IdPressed += OnMenuIdPressed;
        AddChild(_menu);

        _indicator = new StatusIndicator
        {
            Name = "TrayIcon",
            Tooltip = "Monshou No Music",
            Icon = GD.Load<Texture2D>("res://icon.svg"),
        };
        AddChild(_indicator);
        _indicator.Menu = _indicator.GetPathTo(_menu);
        _indicator.Pressed += OnIndicatorPressed;
    }

    /// <summary>Actualiza el tooltip del icono de bandeja. Solo hilo principal.</summary>
    public void SetTooltip(string text)
    {
        if (_indicator is not null)
        {
            _indicator.Tooltip = text.Length > 120 ? text[..120] : text;
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key || _events is null)
        {
            return;
        }

        MediaCommand command = key.Keycode switch
        {
            Key.Mediaplay => (_globalKeyMask & 8) != 0 ? MediaCommand.None : MediaCommand.TogglePlayPause,
            Key.Medianext => (_globalKeyMask & 1) != 0 ? MediaCommand.None : MediaCommand.Next,
            Key.Mediaprevious => (_globalKeyMask & 2) != 0 ? MediaCommand.None : MediaCommand.Previous,
            Key.Mediastop => (_globalKeyMask & 4) != 0 ? MediaCommand.None : MediaCommand.Stop,
            _ => MediaCommand.None,
        };
        if (command == MediaCommand.None)
        {
            return;
        }

        _events.MediaCommands.Publish(new MediaCommandEvent(command, MediaCommandSource.DesktopMediaKey, 0));
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Trae la ventana al frente (también usado por MPRIS Raise). Solo hilo principal.</summary>
    public static void ShowMainWindow()
    {
        if (DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized)
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        }

        DisplayServer.WindowMoveToForeground();
    }

    private void OnIndicatorPressed(long mouseButton, Vector2I mousePosition)
    {
        if (mouseButton == (long)MouseButton.Left)
        {
            ShowMainWindow();
        }
    }

    private void OnMenuIdPressed(long id)
    {
        switch (id)
        {
            case ItemPlayPause: Publish(MediaCommand.TogglePlayPause); break;
            case ItemNext: Publish(MediaCommand.Next); break;
            case ItemPrevious: Publish(MediaCommand.Previous); break;
            case ItemShow: ShowMainWindow(); break;
            case ItemQuit: GetTree().Root.PropagateNotification((int)NotificationWMCloseRequest); GetTree().Quit(); break;
        }
    }

    private void Publish(MediaCommand command) =>
        _events?.MediaCommands.Publish(new MediaCommandEvent(command, MediaCommandSource.SystemTray, 0));

    public override void _ExitTree()
    {
        if (_menu is not null)
        {
            _menu.IdPressed -= OnMenuIdPressed;
        }

        if (_indicator is not null)
        {
            _indicator.Pressed -= OnIndicatorPressed;
        }
    }
}
