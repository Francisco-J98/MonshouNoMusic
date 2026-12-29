using Godot;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Controls;

/// <summary>Acceso rápido (sin asignaciones) a la paleta activa para controles con dibujo propio.</summary>
public static class UiPalette
{
    public static ThemePalette Current => UiContext.Current?.Theme.Palette ?? ThemePalettes.AmoledBase;

    /// <summary>Revisión del tema: cambia cuando la paleta se reaplica (los controles la comparan para redibujar).</summary>
    public static int Revision => UiContext.Current?.Theme.Revision ?? 0;

    public static Color Background => new(Current.Background);

    public static Color Surface => new(Current.Surface);

    public static Color SurfaceVariant => new(Current.SurfaceVariant);

    public static Color OnBackground => new(Current.OnBackground);

    public static Color Muted => new(Current.OnSurfaceMuted);

    public static Color Accent => new(Current.Accent);

    public static Color OnAccent => new(Current.OnAccent);

    public static Color Divider => new(Current.Divider);
}

/// <summary>
/// Base para controles con <c>_Draw</c> propio: redibuja automáticamente cuando cambia la paleta
/// (transición de acento) comparando un entero en <c>_Process</c> (Zero-GC).
/// </summary>
public abstract partial class ThemedControl : Control
{
    private int _revision = -1;

    public override void _Process(double delta)
    {
        int revision = UiPalette.Revision;
        if (revision != _revision)
        {
            _revision = revision;
            QueueRedraw();
            OnPaletteChanged();
        }
    }

    /// <summary>La paleta cambió (transición de acento o de modo).</summary>
    protected virtual void OnPaletteChanged()
    {
    }
}
