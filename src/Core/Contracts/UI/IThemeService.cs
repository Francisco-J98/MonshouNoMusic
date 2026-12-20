using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.UI;

/// <summary>Paleta resuelta (colores RGBA8888 para no depender de Godot en Core).</summary>
public readonly record struct ThemePalette(
    uint Background,
    uint Surface,
    uint SurfaceVariant,
    uint OnBackground,
    uint OnSurfaceMuted,
    uint Accent,
    uint OnAccent,
    uint Divider);

/// <summary>Gestor de temas (Fase 4): modos, acento y extracción de color dominante de carátula.</summary>
public interface IThemeService
{
    ThemeMode Mode { get; }

    ThemePalette Palette { get; }

    void SetMode(ThemeMode mode);

    void SetAccent(uint rgba, bool fromArtwork);

    /// <summary>Extrae el color dominante de píxeles RGBA8 (cuantización Zero-GC).</summary>
    uint ExtractDominantColor(System.ReadOnlySpan<byte> rgba8Pixels, int width, int height);
}
