using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>Interruptor vectorial (52×32 dp dibujado dentro de un área táctil de 48 dp de alto).</summary>
[GlobalClass]
public sealed partial class ToggleSwitch : ThemedControl
{
    private bool _on;
    private float _anim;
    private bool _pressing;

    public ToggleSwitch()
    {
        CustomMinimumSize = new Vector2(64, 48);
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    [Export]
    public bool On
    {
        get => _on;
        set
        {
            _on = value;
            QueueRedraw();
        }
    }

    public event Action<bool>? Toggled;

    public override void _Process(double delta)
    {
        base._Process(delta);
        float target = _on ? 1f : 0f;
        if (Math.Abs(_anim - target) > 0.001f)
        {
            _anim = Mathf.MoveToward(_anim, target, (float)delta * 8f);
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        const float w = 52f, h = 32f;
        Vector2 origin = (Size - new Vector2(w, h)) * 0.5f;
        Color off = UiPalette.OnBackground with { A = 0.22f };
        Color track = off.Lerp(UiPalette.Accent, _anim);
        float r = h * 0.5f;
        DrawCircle(origin + new Vector2(r, r), r, track, true, -1f, true);
        DrawCircle(origin + new Vector2(w - r, r), r, track, true, -1f, true);
        DrawRect(new Rect2(origin + new Vector2(r, 0), new Vector2(w - h, h)), track);
        float knobX = Mathf.Lerp(origin.X + r, origin.X + w - r, _anim);
        Color knob = _on ? UiPalette.OnAccent : UiPalette.OnBackground;
        DrawCircle(new Vector2(knobX, origin.Y + r), r - 4f, knob, true, -1f, true);
        if (HasFocus())
        {
            DrawArc(new Vector2(knobX, origin.Y + r), r + 2f, 0, MathF.Tau, 32, UiPalette.Accent, 2f, true);
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationScrollBegin || what == NotificationMouseExit)
        {
            // Un desplazamiento táctil que empezó sobre el interruptor no debe conmutarlo al soltar.
            _pressing = false;
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }:
                _pressing = true;
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } release:
                if (_pressing && new Rect2(Vector2.Zero, Size).HasPoint(release.Position))
                {
                    Toggle();
                }

                _pressing = false;
                AcceptEvent();
                break;
            case InputEventKey { Pressed: true, Keycode: Key.Space or Key.Enter }:
                Toggle();
                AcceptEvent();
                break;
        }
    }

    private void Toggle()
    {
        _on = !_on;
        QueueRedraw();
        Toggled?.Invoke(_on);
    }
}
