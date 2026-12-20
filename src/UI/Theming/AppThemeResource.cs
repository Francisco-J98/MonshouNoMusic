using Godot;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.UI.Theming;

/// <summary>
/// Definición de tema como <see cref="Resource"/> de Godot (<c>res://themes/*.tres</c>): editable desde
/// el inspector del editor y sustituible sin recompilar. <see cref="ThemeService"/> carga los tres
/// presets (AMOLED, Pizarra y Claro) y, si un recurso falta o está corrupto, usa
/// <see cref="ThemePalettes"/> como respaldo compilado.
/// </summary>
[GlobalClass]
public partial class AppThemeResource : Resource
{
    [Export] public ThemeMode Mode { get; set; } = ThemeMode.AmoledBlack;

    [Export] public Color Background { get; set; } = new(0, 0, 0);

    [Export] public Color Surface { get; set; } = new(0.055f, 0.055f, 0.063f);

    [Export] public Color SurfaceVariant { get; set; } = new(0.102f, 0.102f, 0.118f);

    [Export] public Color OnBackground { get; set; } = new(1, 1, 1);

    [Export] public Color OnSurfaceMuted { get; set; } = new(0.627f, 0.627f, 0.659f);

    [Export] public Color Divider { get; set; } = new(1, 1, 1, 0.08f);

    /// <summary>Acento por defecto del tema (el usuario puede sobrescribirlo).</summary>
    [Export] public Color DefaultAccent { get; set; } = new(0.486f, 0.361f, 1f);

    /// <summary>Radio de esquinas de tarjetas y botones (dp).</summary>
    [Export(PropertyHint.Range, "0,32,1")] public int CornerRadius { get; set; } = 12;

    /// <summary>Tamaño de fuente base (dp).</summary>
    [Export(PropertyHint.Range, "10,28,1")] public int BaseFontSize { get; set; } = 16;

    public ThemePalette ToPalette() => new(
        Background.ToRgba32(),
        Surface.ToRgba32(),
        SurfaceVariant.ToRgba32(),
        OnBackground.ToRgba32(),
        OnSurfaceMuted.ToRgba32(),
        DefaultAccent.ToRgba32(),
        ColorMath.OnColor(DefaultAccent.ToRgba32()),
        Divider.ToRgba32());

    /// <summary>Crea el recurso equivalente a una paleta compilada.</summary>
    public static AppThemeResource FromPalette(ThemeMode mode, in ThemePalette palette) => new()
    {
        Mode = mode,
        Background = new Color(palette.Background),
        Surface = new Color(palette.Surface),
        SurfaceVariant = new Color(palette.SurfaceVariant),
        OnBackground = new Color(palette.OnBackground),
        OnSurfaceMuted = new Color(palette.OnSurfaceMuted),
        Divider = new Color(palette.Divider),
        DefaultAccent = new Color(palette.Accent),
    };
}
