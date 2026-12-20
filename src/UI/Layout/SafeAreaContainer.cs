using System;
using Godot;

namespace MonshouNoMusic.UI.Layout;

/// <summary>
/// <see cref="MarginContainer"/> que respeta el área segura del dispositivo:
/// <c>DisplayServer.GetDisplaySafeArea()</c> (barras del sistema, esquinas redondeadas) y
/// <c>DisplayServer.GetDisplayCutouts()</c> (notch / perforación de cámara), convertidos de píxeles de
/// pantalla a unidades de canvas (dp). En móvil también reserva la altura del teclado virtual mientras
/// un campo de texto tiene el foco. Solo recalcula al cambiar tamaño/orientación o el teclado (no cada frame).
/// </summary>
[GlobalClass]
public sealed partial class SafeAreaContainer : MarginContainer
{
    private Window? _root;
    private int _keyboardHeight = -1;
    private bool _mobile;
    private Rect2I _lastSafe;
    private double _safePoll;

    /// <summary>Margen mínimo adicional (dp) en todos los lados.</summary>
    [Export] public int ExtraMargin { get; set; }

    /// <summary>Aplicar en desktop (normalmente no: la ventana no está a pantalla completa).</summary>
    [Export] public bool ApplyOnDesktop { get; set; }

    public Vector4I Insets { get; private set; }

    public override void _Ready()
    {
        _mobile = OS.HasFeature("mobile");
        _root = GetTree().Root;
        _root.SizeChanged += Recompute;
        SetProcess(_mobile);
        Recompute();
    }

    public override void _ExitTree()
    {
        if (_root is not null && IsInstanceValid(_root))
        {
            _root.SizeChanged -= Recompute;
        }
    }

    public override void _Process(double delta)
    {
        int keyboard = DisplayServer.VirtualKeyboardGetHeight();
        if (keyboard != _keyboardHeight)
        {
            _keyboardHeight = keyboard;
            Recompute();
        }

        // Android entrega los insets de las barras del sistema después del primer frame y los cambia al
        // girar, al mostrar/ocultar la barra de navegación o al volver de multiventana sin que cambie el
        // tamaño de la ventana: se sondean cada 0,5 s (un Rect2I por valor, sin asignaciones).
        _safePoll -= delta;
        if (_safePoll <= 0)
        {
            _safePoll = 0.5;
            Rect2I safe = DisplayServer.GetDisplaySafeArea();
            if (safe != _lastSafe)
            {
                _lastSafe = safe;
                Recompute();
            }
        }
    }

    public void Recompute()
    {
        if (_root is null)
        {
            return;
        }

        int left = 0, top = 0, right = 0, bottom = 0;
        if (_mobile || ApplyOnDesktop)
        {
            Vector2I window = DisplayServer.WindowGetSize();
            Vector2 visible = _root.GetVisibleRect().Size;
            if (window.X > 0 && window.Y > 0 && visible.X > 0 && visible.Y > 0)
            {
                float sx = visible.X / window.X;
                float sy = visible.Y / window.Y;
                Rect2I safe = DisplayServer.GetDisplaySafeArea();
                if (safe.Size.X > 0 && safe.Size.Y > 0)
                {
                    left = Math.Max(0, safe.Position.X);
                    top = Math.Max(0, safe.Position.Y);
                    right = Math.Max(0, window.X - safe.End.X);
                    bottom = Math.Max(0, window.Y - safe.End.Y);
                }

                // Recortes de pantalla: se amplía el margen del borde al que toca cada recorte.
                foreach (Rect2 cutout in DisplayServer.GetDisplayCutouts())
                {
                    ApplyCutout(cutout, window, ref left, ref top, ref right, ref bottom);
                }

                if (_mobile && _keyboardHeight > 0 && GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit)
                {
                    bottom = Math.Max(bottom, _keyboardHeight);
                }

                left = (int)MathF.Ceiling(left * sx);
                right = (int)MathF.Ceiling(right * sx);
                top = (int)MathF.Ceiling(top * sy);
                bottom = (int)MathF.Ceiling(bottom * sy);
            }
        }

        left += ExtraMargin;
        right += ExtraMargin;
        top += ExtraMargin;
        bottom += ExtraMargin;
        var insets = new Vector4I(left, top, right, bottom);
        if (insets == Insets)
        {
            return;
        }

        Insets = insets;
        AddThemeConstantOverride(Theming.ThemeNames.MarginLeft, left);
        AddThemeConstantOverride(Theming.ThemeNames.MarginTop, top);
        AddThemeConstantOverride(Theming.ThemeNames.MarginRight, right);
        AddThemeConstantOverride(Theming.ThemeNames.MarginBottom, bottom);
    }

    /// <summary>Puro: amplía el inset del borde más cercano al recorte (testeable).</summary>
    public static void ApplyCutout(Rect2 cutout, Vector2I window, ref int left, ref int top, ref int right, ref int bottom)
    {
        if (cutout.Size.X <= 0 || cutout.Size.Y <= 0)
        {
            return;
        }

        float dTop = cutout.Position.Y;
        float dBottom = window.Y - cutout.End.Y;
        float dLeft = cutout.Position.X;
        float dRight = window.X - cutout.End.X;
        float min = MathF.Min(MathF.Min(dTop, dBottom), MathF.Min(dLeft, dRight));
        if (min == dTop)
        {
            top = Math.Max(top, (int)MathF.Ceiling(cutout.End.Y));
        }
        else if (min == dBottom)
        {
            bottom = Math.Max(bottom, (int)MathF.Ceiling(window.Y - cutout.Position.Y));
        }
        else if (min == dLeft)
        {
            left = Math.Max(left, (int)MathF.Ceiling(cutout.End.X));
        }
        else
        {
            right = Math.Max(right, (int)MathF.Ceiling(window.X - cutout.Position.X));
        }
    }
}
