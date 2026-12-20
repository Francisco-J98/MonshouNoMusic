using System;

namespace MonshouNoMusic.Metadata.Artwork;

/// <summary>Región cuadrada de recorte en píxeles de la imagen de origen.</summary>
public readonly record struct CropRegion(float X, float Y, float Size)
{
    public bool IsEmpty => Size <= 0;
}

/// <summary>
/// Matemática pura del recortador de carátulas (sin Godot, testeable y sin asignaciones): encaje
/// inicial, zoom anclado al punto de pellizco/rueda, desplazamiento y restricción a los bordes.
/// Las carátulas se recortan siempre en cuadrado (formato universal de portadas).
/// </summary>
public static class ArtworkCropMath
{
    /// <summary>Lado mínimo del recorte en píxeles de origen (evita portadas pixeladas).</summary>
    public const float MinimumSize = 64f;

    /// <summary>Mayor cuadrado centrado que cabe en la imagen.</summary>
    public static CropRegion FitSquare(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return default;
        }

        float size = Math.Min(width, height);
        return new CropRegion((width - size) * 0.5f, (height - size) * 0.5f, size);
    }

    /// <summary>Restringe tamaño y posición para que el recorte quede dentro de la imagen.</summary>
    public static CropRegion Clamp(CropRegion region, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return default;
        }

        float max = Math.Min(width, height);
        float min = Math.Min(MinimumSize, max);
        float size = float.IsFinite(region.Size) ? Math.Clamp(region.Size, min, max) : max;
        float x = float.IsFinite(region.X) ? Math.Clamp(region.X, 0, width - size) : 0;
        float y = float.IsFinite(region.Y) ? Math.Clamp(region.Y, 0, height - size) : 0;
        return new CropRegion(x, y, size);
    }

    /// <summary>
    /// Zoom: <paramref name="factor"/> &gt; 1 acerca (recorte más pequeño). El punto
    /// (<paramref name="anchorX"/>, <paramref name="anchorY"/>), normalizado 0..1 dentro del recorte,
    /// permanece fijo en pantalla, como en un pellizco.
    /// </summary>
    public static CropRegion Zoom(CropRegion region, float factor, float anchorX, float anchorY, int width, int height)
    {
        if (!(factor > 0) || !float.IsFinite(factor))
        {
            return Clamp(region, width, height);
        }

        anchorX = Math.Clamp(anchorX, 0, 1);
        anchorY = Math.Clamp(anchorY, 0, 1);
        float pivotX = region.X + (region.Size * anchorX);
        float pivotY = region.Y + (region.Size * anchorY);
        float max = Math.Min(width, height);
        float newSize = Math.Clamp(region.Size / factor, Math.Min(MinimumSize, max), max);
        return Clamp(new CropRegion(pivotX - (newSize * anchorX), pivotY - (newSize * anchorY), newSize), width, height);
    }

    /// <summary>Desplaza el recorte en píxeles de origen.</summary>
    public static CropRegion Pan(CropRegion region, float dx, float dy, int width, int height) =>
        Clamp(region with { X = region.X + dx, Y = region.Y + dy }, width, height);

    /// <summary>Convierte un desplazamiento en píxeles de pantalla a píxeles de origen.</summary>
    public static float ScreenToSource(float screenDelta, float displayedSizePx, CropRegion region) =>
        displayedSizePx > 0 ? screenDelta * region.Size / displayedSizePx : 0;

    /// <summary>Región equivalente tras rotar la imagen 90° en sentido horario (ancho/alto originales).</summary>
    public static CropRegion RotateClockwise(CropRegion region, int width, int height) =>
        Clamp(new CropRegion(height - region.Y - region.Size, region.X, region.Size), height, width);

    /// <summary>Región equivalente tras rotar 90° antihorario.</summary>
    public static CropRegion RotateCounterClockwise(CropRegion region, int width, int height) =>
        Clamp(new CropRegion(region.Y, width - region.X - region.Size, region.Size), height, width);

    /// <summary>Región equivalente tras voltear horizontalmente.</summary>
    public static CropRegion FlipHorizontal(CropRegion region, int width, int height) =>
        Clamp(region with { X = width - region.X - region.Size }, width, height);

    /// <summary>Lado de salida: el del recorte limitado a <paramref name="maxOutput"/> (nunca se amplía).</summary>
    public static int OutputSize(CropRegion region, int maxOutput) =>
        Math.Max(1, Math.Min((int)MathF.Round(region.Size), Math.Max(1, maxOutput)));
}
