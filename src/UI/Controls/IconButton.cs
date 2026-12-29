using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Botón de icono vectorial con objetivo táctil ≥ 48 dp. Variantes: plano (por defecto), relleno con
/// acento (<see cref="Filled"/>, p. ej. Play) y estado activo (<see cref="Active"/>: icono en acento,
/// p. ej. aleatorio activado). Accesible por teclado (foco + Intro/Espacio de <see cref="BaseButton"/>).
/// </summary>
[GlobalClass]
public sealed partial class IconButton : Button
{
    private IconKind _icon;
    private bool _active;
    private bool _filled;
    private float _iconScale = 0.5f;
    private int _revision = -1;

    public IconButton()
    {
        CustomMinimumSize = new Vector2(48, 48);
        FocusMode = FocusModeEnum.All;
        ThemeTypeVariation = Theming.ThemeNames.FlatButton;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        ClipText = true;
    }

    public IconButton(IconKind icon, string tooltip, float size = 48f) : this()
    {
        _icon = icon;
        TooltipText = tooltip;
        CustomMinimumSize = new Vector2(Math.Max(48f, size), Math.Max(48f, size));
    }

    [Export]
    public IconKind Glyph
    {
        get => _icon;
        set
        {
            if (_icon != value)
            {
                _icon = value;
                QueueRedraw();
            }
        }
    }

    /// <summary>Icono en color de acento (estado "encendido").</summary>
    [Export]
    public bool Active
    {
        get => _active;
        set
        {
            if (_active != value)
            {
                _active = value;
                QueueRedraw();
            }
        }
    }

    /// <summary>Círculo de acento detrás del icono (acción principal).</summary>
    [Export]
    public bool Filled
    {
        get => _filled;
        set
        {
            _filled = value;
            QueueRedraw();
        }
    }

    /// <summary>Fracción del lado ocupada por el icono.</summary>
    [Export(PropertyHint.Range, "0.2,1,0.05")]
    public float IconScale
    {
        get => _iconScale;
        set
        {
            _iconScale = Math.Clamp(value, 0.2f, 1f);
            QueueRedraw();
        }
    }

    public override void _Process(double delta)
    {
        int revision = UiPalette.Revision;
        if (revision != _revision)
        {
            _revision = revision;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        float side = MathF.Min(size.X, size.Y);
        Vector2 center = size * 0.5f;
        Color iconColor;
        if (_filled)
        {
            Color accent = UiPalette.Accent;
            if (ButtonPressed || IsPressed())
            {
                accent = accent.Darkened(0.12f);
            }

            DrawCircle(center, side * 0.5f, accent, true, -1f, true);
            iconColor = UiPalette.OnAccent;
        }
        else
        {
            iconColor = _active ? UiPalette.Accent : UiPalette.OnBackground;
        }

        if (Disabled)
        {
            iconColor = iconColor with { A = 0.38f };
        }

        float iconSide = side * _iconScale;
        var rect = new Rect2(center - new Vector2(iconSide, iconSide) * 0.5f, new Vector2(iconSide, iconSide));
        IconPainter.Draw(this, _icon, rect, iconColor);
        if (_active && !_filled)
        {
            DrawCircle(new Vector2(center.X, center.Y + (iconSide * 0.5f) + 5f), 2f, iconColor, true, -1f, true);
        }
    }
}
