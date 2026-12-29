namespace MonshouNoMusic.Core.Domain;

/// <summary>Región cuadrada de recorte en píxeles de la imagen de origen.</summary>
public readonly record struct CropRegion(float X, float Y, float Size)
{
    public bool IsEmpty => Size <= 0;
}
