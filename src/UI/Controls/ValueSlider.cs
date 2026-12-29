using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Deslizador vectorial horizontal o vertical (barra de progreso, volumen, bandas del ecualizador).
/// <list type="bullet">
/// <item>Área táctil ≥ 48 dp aunque la pista mida 4 dp; el pulgar crece al arrastrar.</item>
/// <item>Modo bipolar (<see cref="Bipolar"/>): el relleno parte del centro (ganancias ±dB).</item>
/// <item>Eventos: <see cref="ValueChanged"/> durante el arrastre y <see cref="ValueCommitted"/> al soltar
/// (el seek de audio se hace al soltar para no saturar el decodificador).</item>
/// <item>Asignar <see cref="Value"/> cada frame es Zero-GC: solo redibuja si cambia más de 0,05 px.</item>
/// </list>
/// </summary>
[GlobalClass]
public sealed partial class ValueSlider : ThemedControl
{
    private double _min;
    private double _max = 1;
    private double _value;
    private bool _dragging;
    private bool _vertical;

    public ValueSlider()
    {
        CustomMinimumSize = new Vector2(48, 48);
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    [Export]
    public bool Vertical
    {
        get => _vertical;
        set
        {
            _vertical = value;
            QueueRedraw();
        }
    }

    [Export] public bool Bipolar { get; set; }

    /// <summary>Paso para teclado/rueda (en unidades de valor).</summary>
    [Export] public double Step { get; set; } = 0.02;

    [Export] public float TrackThickness { get; set; } = 4f;

    [Export] public float ThumbRadius { get; set; } = 7f;

    public double MinValue
    {
        get => _min;
        set
        {
            _min = value;
            Value = _value;
        }
    }

    public double MaxValue
    {
        get => _max;
        set
        {
            _max = value;
            Value = _value;
        }
    }

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(double.IsFinite(value) ? value : _min, _min, Math.Max(_min, _max));
            double range = Math.Max(1e-9, _max - _min);
            float length = _vertical ? Size.Y : Size.X;
            bool visibleChange = Math.Abs(clamped - _value) / range * Math.Max(1f, length) > 0.05;
            _value = clamped;
            if (visibleChange)
            {
                QueueRedraw();
            }
        }
    }

    /// <summary>Valor normalizado 0..1.</summary>
    public double Ratio => (_value - _min) / Math.Max(1e-9, _max - _min);

    public bool IsDragging => _dragging;

    public event Action<double>? ValueChanged;

    public event Action<double>? ValueCommitted;

    public override void _Draw()
    {
        Vector2 size = Size;
        Color track = UiPalette.OnBackground with { A = 0.18f };
        Color fill = UiPalette.Accent;
        float ratio = (float)Ratio;
        float thick = TrackThickness;
        float radius = _dragging || HasFocus() ? ThumbRadius * 1.35f : ThumbRadius;
        if (!_vertical)
        {
            float pad = ThumbRadius * 1.4f;
            float y = size.Y * 0.5f;
            float x0 = pad;
            float x1 = Math.Max(pad, size.X - pad);
            float xv = x0 + ((x1 - x0) * ratio);
            DrawLine(new Vector2(x0, y), new Vector2(x1, y), track, thick, true);
            float from = Bipolar ? (x0 + x1) * 0.5f : x0;
            DrawLine(new Vector2(from, y), new Vector2(xv, y), fill, thick, true);
            DrawCircle(new Vector2(xv, y), radius, fill, true, -1f, true);
        }
        else
        {
            float pad = ThumbRadius * 1.4f;
            float x = size.X * 0.5f;
            float y0 = Math.Max(pad, size.Y - pad);
            float y1 = pad;
            float yv = y0 + ((y1 - y0) * ratio);
            DrawLine(new Vector2(x, y0), new Vector2(x, y1), track, thick, true);
            float from = Bipolar ? (y0 + y1) * 0.5f : y0;
            DrawLine(new Vector2(x, from), new Vector2(x, yv), fill, thick, true);
            DrawCircle(new Vector2(x, yv), radius, fill, true, -1f, true);
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } mb:
                if (mb.Pressed)
                {
                    _dragging = true;
                    GrabFocus(true);
                    SetFromPosition(mb.Position);
                }
                else if (_dragging)
                {
                    _dragging = false;
                    QueueRedraw();
                    ValueCommitted?.Invoke(_value);
                }

                AcceptEvent();
                break;
            case InputEventMouseMotion mm when _dragging:
                SetFromPosition(mm.Position);
                AcceptEvent();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelRight }:
                Nudge(Step);
                AcceptEvent();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown or MouseButton.WheelLeft }:
                Nudge(-Step);
                AcceptEvent();
                break;
            case InputEventKey { Pressed: true } key:
                double delta = key.Keycode switch
                {
                    Key.Right or Key.Up => Step,
                    Key.Left or Key.Down => -Step,
                    Key.Pageup => Step * 5,
                    Key.Pagedown => -Step * 5,
                    _ => 0,
                };
                if (delta != 0)
                {
                    Nudge(delta);
                    AcceptEvent();
                }

                break;
        }
    }

    private void Nudge(double ratioDelta)
    {
        double range = _max - _min;
        Value = _value + (ratioDelta * range);
        QueueRedraw();
        ValueChanged?.Invoke(_value);
        ValueCommitted?.Invoke(_value);
    }

    private void SetFromPosition(Vector2 position)
    {
        float pad = ThumbRadius * 1.4f;
        double ratio = _vertical
            ? 1.0 - ((position.Y - pad) / Math.Max(1f, Size.Y - (2 * pad)))
            : (position.X - pad) / Math.Max(1f, Size.X - (2 * pad));
        ratio = Math.Clamp(ratio, 0, 1);
        Value = _min + (ratio * (_max - _min));
        QueueRedraw();
        ValueChanged?.Invoke(_value);
    }
}
