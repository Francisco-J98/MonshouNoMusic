using System;
using Godot;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Controls;

/// <summary>Avisos breves no modales (snackbar) en la parte inferior; no bloquean la entrada.</summary>
[GlobalClass]
public sealed partial class ToastHost : Control
{
    private const float VisibleSeconds = 2.6f;
    private readonly PanelContainer _panel = new() { ThemeTypeVariation = ThemeNames.ToastPanel };
    private readonly Label _label = new();
    private float _remaining;
    private float _alpha;

    /// <summary>Distancia al borde inferior (dp), p. ej. por encima del mini reproductor.</summary>
    public float BottomOffset { get; set; } = 96f;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            NodeLifetime.FreeDetached(_panel, _label);
        }
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        _panel.MouseFilter = MouseFilterEnum.Ignore;
        _label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _label.MouseFilter = MouseFilterEnum.Ignore;
        _panel.AddChild(_label);
        AddChild(_panel);
        _panel.Modulate = Colors.Transparent;
        Resized += Reposition;
    }

    public void Show(string message)
    {
        _label.Text = message;
        _remaining = VisibleSeconds + (message.Length * 0.02f);
        Reposition();
    }

    public override void _Process(double delta)
    {
        float target = _remaining > 0 ? 1f : 0f;
        _remaining -= (float)delta;
        if (Math.Abs(_alpha - target) > 0.001f)
        {
            _alpha = Mathf.MoveToward(_alpha, target, (float)delta * 6f);
            _panel.Modulate = new Color(1, 1, 1, _alpha);
            Reposition();
        }
    }

    private void Reposition()
    {
        float width = Math.Max(Math.Min(Size.X - 32f, 520f), 0f);
        _panel.Size = new Vector2(width, 0);
        _panel.ResetSize();
        _panel.Size = new Vector2(width, _panel.Size.Y);
        _panel.Position = new Vector2((Size.X - width) * 0.5f, Size.Y - BottomOffset - _panel.Size.Y + ((1f - _alpha) * 16f));
    }
}
