using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Resplandor ambiental del reproductor: un degradado vertical del color de acento (que sigue a la carátula
/// cuando «Acento según la carátula» está activo) que se funde con el fondo. Se redibuja solo cuando cambia
/// la paleta o el tamaño; no usa texturas ni asigna memoria.
/// </summary>
public sealed partial class AmbientGlow : ThemedControl
{
    public AmbientGlow()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    /// <summary>Opacidad del acento en el borde superior.</summary>
    public float Strength { get; set; } = 0.3f;

    /// <summary>Fracción de la altura que cubre el degradado.</summary>
    public float Reach { get; set; } = 0.7f;

    public override void _Ready() => Resized += QueueRedraw;

    public override void _Draw()
    {
        Color accent = UiPalette.Accent;
        RoundedPainter.VerticalGradient(
            this,
            new Rect2(Vector2.Zero, new Vector2(Size.X, Size.Y * Reach)),
            accent with { A = Strength },
            accent with { A = 0f });
    }
}
