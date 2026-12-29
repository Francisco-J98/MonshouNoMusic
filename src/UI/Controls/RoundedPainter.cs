using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Rectángulos redondeados con borde suavizado para controles con <c>_Draw</c> propio (resaltados de fila,
/// píldoras de navegación). Reutiliza un único <see cref="StyleBoxFlat"/>: cada llamada emite sus comandos de
/// dibujo con el color y el radio del momento, así que no se crea nada por dibujo (Zero-GC). Solo hilo principal.
/// </summary>
public static class RoundedPainter
{
    private static StyleBoxFlat? s_box;
    private static int s_radius = -1;

    public static void Fill(CanvasItem canvas, Rect2 rect, Color color, float radius)
    {
        if (rect.Size.X <= 0 || rect.Size.Y <= 0 || color.A <= 0f)
        {
            return;
        }

        StyleBoxFlat box = s_box ??= new StyleBoxFlat { AntiAliasing = true, AntiAliasingSize = 1f };
        int r = (int)MathF.Round(MathF.Min(radius, MathF.Min(rect.Size.X, rect.Size.Y) * 0.5f));
        if (r != s_radius)
        {
            s_radius = r;
            box.SetCornerRadiusAll(r);
        }

        box.BgColor = color;
        box.Draw(canvas.GetCanvasItem(), rect);
    }

    /// <summary>Degradado vertical (arriba → abajo) sin texturas: un cuadrilátero con color por vértice.</summary>
    public static void VerticalGradient(CanvasItem canvas, Rect2 rect, Color top, Color bottom)
    {
        if (rect.Size.X <= 0 || rect.Size.Y <= 0)
        {
            return;
        }

        s_points[0] = rect.Position;
        s_points[1] = new Vector2(rect.End.X, rect.Position.Y);
        s_points[2] = rect.End;
        s_points[3] = new Vector2(rect.Position.X, rect.End.Y);
        s_colors[0] = top;
        s_colors[1] = top;
        s_colors[2] = bottom;
        s_colors[3] = bottom;
        canvas.DrawPolygon(s_points, s_colors);
    }

    private static readonly Vector2[] s_points = new Vector2[4];
    private static readonly Color[] s_colors = new Color[4];

    /// <summary>Libera el recurso compartido al cerrar la interfaz.</summary>
    public static void Release()
    {
        s_box?.Dispose();
        s_box = null;
        s_radius = -1;
    }
}
