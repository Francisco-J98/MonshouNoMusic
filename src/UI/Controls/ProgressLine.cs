using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>Línea de progreso fina (mini reproductor). Asignar <see cref="Value"/> cada frame es Zero-GC.</summary>
[GlobalClass]
public sealed partial class ProgressLine : ThemedControl
{
    private double _value;

    public ProgressLine()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(0, 2);
    }

    public double Value
    {
        get => _value;
        set
        {
            double v = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            if (Math.Abs(v - _value) * Math.Max(1f, Size.X) > 0.25)
            {
                _value = v;
                QueueRedraw();
            }
        }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), UiPalette.OnBackground with { A = 0.12f });
        DrawRect(new Rect2(0, 0, (float)(Size.X * _value), Size.Y), UiPalette.Accent);
    }
}
