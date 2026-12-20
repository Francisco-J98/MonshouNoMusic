using System;
using Godot;

namespace MonshouNoMusic.UI.Gestures;

/// <summary>
/// Reconocedor de gestos táctiles/ratón para un área (carátula, mini reproductor, modo coche):
/// toque, doble toque, pulsación larga y swipe en 4 direcciones, con seguimiento del dedo en tiempo
/// real (<see cref="DragOffset"/>) para animaciones que "se pegan" al dedo. Usa los eventos de ratón,
/// que Godot emula a partir del táctil (<c>emulate_mouse_from_touch</c>), así un único camino de código
/// sirve en Android y desktop. Zero-GC: solo structs y campos.
/// </summary>
[GlobalClass]
public sealed partial class SwipeArea : Control
{
    private bool _down;
    private bool _moved;
    private bool _longFired;
    private Vector2 _start;
    private Vector2 _last;
    private double _pressClock;
    private double _clock;
    private double _lastTapClock = -10;
    private Vector2 _velocity;
    private double _lastMoveClock;
    private bool _pendingTap;

    public SwipeArea()
    {
        MouseFilter = MouseFilterEnum.Stop;
    }

    /// <summary>Permite swipes horizontales.</summary>
    [Export] public bool Horizontal { get; set; } = true;

    /// <summary>Permite swipes verticales.</summary>
    [Export] public bool Vertical { get; set; } = true;

    /// <summary>Esperar al doble toque antes de emitir el toque simple.</summary>
    [Export] public bool DetectDoubleTap { get; set; }

    /// <summary>Desplazamiento actual del dedo desde la pulsación (0 si no hay arrastre).</summary>
    public Vector2 DragOffset { get; private set; }

    public bool IsDragging => _down && _moved;

    public event Action<GestureKind>? Gesture;

    /// <summary>Arrastre en curso (para efectos de seguimiento).</summary>
    public event Action<Vector2>? Dragged;

    /// <summary>Arrastre terminado sin swipe (para volver a la posición de reposo).</summary>
    public event Action? DragCancelled;

    public override void _Process(double delta)
    {
        _clock += delta;
        if (_down && !_moved && !_longFired && _clock - _pressClock >= GestureMath.LongPressSeconds)
        {
            _longFired = true;
            Gesture?.Invoke(GestureKind.LongPress);
        }

        if (_pendingTap && _clock - _lastTapClock > GestureMath.DoubleTapSeconds)
        {
            _pendingTap = false;
            Gesture?.Invoke(GestureKind.Tap);
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } mb:
                if (mb.Pressed)
                {
                    _down = true;
                    _moved = false;
                    _longFired = false;
                    _start = mb.Position;
                    _last = mb.Position;
                    _pressClock = _clock;
                    _lastMoveClock = _clock;
                    _velocity = Vector2.Zero;
                    DragOffset = Vector2.Zero;
                }
                else if (_down)
                {
                    _down = false;
                    Release(mb.Position, mb.Canceled);
                }

                AcceptEvent();
                break;
            case InputEventMouseMotion mm when _down:
                Vector2 offset = mm.Position - _start;
                if (!_moved && offset.Length() > GestureMath.TouchSlopDp)
                {
                    _moved = true;
                }

                double dt = _clock - _lastMoveClock;
                if (dt > 1e-4)
                {
                    Vector2 instant = (mm.Position - _last) / (float)dt;
                    _velocity = _velocity.Lerp(instant, 0.6f);
                }

                _last = mm.Position;
                _lastMoveClock = _clock;
                if (_moved)
                {
                    DragOffset = new Vector2(Horizontal ? offset.X : 0, Vertical ? offset.Y : 0);
                    Dragged?.Invoke(DragOffset);
                }

                AcceptEvent();
                break;
        }
    }

    private void Release(Vector2 position, bool canceled)
    {
        Vector2 d = position - _start;
        DragOffset = Vector2.Zero;
        if (canceled)
        {
            DragCancelled?.Invoke();
            return;
        }

        if (_longFired)
        {
            DragCancelled?.Invoke();
            return;
        }

        if (_clock - _lastMoveClock > 0.12)
        {
            _velocity = Vector2.Zero; // se detuvo antes de soltar
        }

        GestureKind kind = GestureMath.ClassifyRelease(d.X, d.Y, (float)(_clock - _pressClock), _velocity.X, _velocity.Y);
        bool allowed = kind switch
        {
            GestureKind.SwipeLeft or GestureKind.SwipeRight => Horizontal,
            GestureKind.SwipeUp or GestureKind.SwipeDown => Vertical,
            _ => true,
        };

        if (!allowed || kind == GestureKind.None || kind == GestureKind.LongPress)
        {
            DragCancelled?.Invoke();
            return;
        }

        if (kind == GestureKind.Tap)
        {
            if (DetectDoubleTap)
            {
                if (_pendingTap && _clock - _lastTapClock <= GestureMath.DoubleTapSeconds)
                {
                    _pendingTap = false;
                    Gesture?.Invoke(GestureKind.DoubleTap);
                    return;
                }

                _pendingTap = true;
                _lastTapClock = _clock;
                return;
            }

            Gesture?.Invoke(GestureKind.Tap);
            return;
        }

        Gesture?.Invoke(kind);
    }
}
