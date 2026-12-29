using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.UI.Theming;

/// <summary>
/// Paletas base de cada modo (sin Godot, testeables). El acento se ajusta en contraste (≥ 3:1,
/// WCAG para componentes gráficos) contra el fondo y se calcula su color "sobre acento".
/// </summary>
public static class ThemePalettes
{
    /// <summary>AMOLED puro: píxeles apagados (#000000) para ahorro real de batería en OLED.</summary>
    public static ThemePalette AmoledBase => new(
        Background: 0x000000FF,
        Surface: 0x0E0E10FF,
        SurfaceVariant: 0x1A1A1EFF,
        OnBackground: 0xFFFFFFFF,
        OnSurfaceMuted: 0xA0A0A8FF,
        Accent: 0x7C5CFFFF,
        OnAccent: 0xFFFFFFFF,
        Divider: 0xFFFFFF14);

    /// <summary>Pizarra (#121212, Material dark).</summary>
    public static ThemePalette SlateBase => new(
        Background: 0x121212FF,
        Surface: 0x1E1E1EFF,
        SurfaceVariant: 0x2A2A2AFF,
        OnBackground: 0xECECECFF,
        OnSurfaceMuted: 0x9E9E9EFF,
        Accent: 0x7C5CFFFF,
        OnAccent: 0xFFFFFFFF,
        Divider: 0xFFFFFF1F);

    public static ThemePalette LightBase => new(
        Background: 0xFAFAFAFF,
        Surface: 0xFFFFFFFF,
        SurfaceVariant: 0xEFEFF3FF,
        OnBackground: 0x121212FF,
        OnSurfaceMuted: 0x5F6368FF,
        Accent: 0x7C5CFFFF,
        OnAccent: 0xFFFFFFFF,
        Divider: 0x0000001F);

    /// <summary>
    /// Estelar: azul noche casi negro, superficies índigo apagadas y texto color luz de estrella. Sobrio:
    /// el «espacio» lo pone un campo de estrellas tenue detrás del contenido, no los colores.
    /// </summary>
    public static ThemePalette StellarBase => new(
        Background: 0x05070FFF,
        Surface: 0x0C1122FF,
        SurfaceVariant: 0x151C33FF,
        OnBackground: 0xE6EAF5FF,
        OnSurfaceMuted: 0x8B93AEFF,
        Accent: 0x8FA6FFFF,
        OnAccent: 0x05070FFF,
        Divider: 0xC8D2FF1A);

    /// <summary>Modo efectivo: <see cref="ThemeMode.System"/> se resuelve con el modo oscuro del SO.</summary>
    public static ThemeMode Effective(ThemeMode mode, bool systemIsDark) =>
        mode == ThemeMode.System ? (systemIsDark ? ThemeMode.AmoledBlack : ThemeMode.Light) : mode;

    public static ThemePalette Base(ThemeMode effectiveMode) => effectiveMode switch
    {
        ThemeMode.Slate => SlateBase,
        ThemeMode.Light => LightBase,
        ThemeMode.Stellar => StellarBase,
        _ => AmoledBase,
    };

    /// <summary>Aplica un acento a una paleta base, garantizando contraste y color de texto legible.</summary>
    public static ThemePalette WithAccent(in ThemePalette basePalette, uint accentRgba)
    {
        uint accent = ColorMath.EnsureContrast(ColorMath.WithAlpha(accentRgba, 255), basePalette.Background, 3.0);
        return basePalette with { Accent = accent, OnAccent = ColorMath.OnColor(accent) };
    }

    public static ThemePalette Resolve(ThemeMode mode, bool systemIsDark, uint accentRgba) =>
        WithAccent(Base(Effective(mode, systemIsDark)), accentRgba);

    /// <summary>Interpolación de paleta completa (transiciones suaves de acento por carátula).</summary>
    public static ThemePalette Lerp(in ThemePalette a, in ThemePalette b, float t) => new(
        ColorMath.Lerp(a.Background, b.Background, t),
        ColorMath.Lerp(a.Surface, b.Surface, t),
        ColorMath.Lerp(a.SurfaceVariant, b.SurfaceVariant, t),
        ColorMath.Lerp(a.OnBackground, b.OnBackground, t),
        ColorMath.Lerp(a.OnSurfaceMuted, b.OnSurfaceMuted, t),
        ColorMath.Lerp(a.Accent, b.Accent, t),
        ColorMath.Lerp(a.OnAccent, b.OnAccent, t),
        ColorMath.Lerp(a.Divider, b.Divider, t));

    /// <summary>Acentos predefinidos ofrecidos en Ajustes (RGBA8888).</summary>
    public static System.ReadOnlySpan<uint> PresetAccents =>
    [
        0x7C5CFFFF, // violeta (por defecto)
        0x1DB954FF, // verde
        0x2D9CDBFF, // azul
        0xFF5A5FFF, // coral
        0xFFB020FF, // ámbar
        0xE040FBFF, // magenta
        0x00BFA5FF, // turquesa
        0xF4F4F4FF, // blanco hueso
    ];
}
