using System;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Metadata;

/// <summary>
/// Editor de una carátula: cargar, girar, voltear, recortar en cuadrado y exportar. Genérico, como
/// <see cref="IArtworkCache{TTexture}"/>, para que Core no dependa del tipo de textura del motor.
/// <see cref="IDisposable.Dispose"/> descarta la imagen; después se puede volver a cargar otra.
/// </summary>
public interface IArtworkEditor<out TTexture> : IDisposable where TTexture : class
{
    bool IsLoaded { get; }

    int SourceWidth { get; }

    int SourceHeight { get; }

    /// <summary>Recorte actual en píxeles de origen (siempre válido tras cargar).</summary>
    CropRegion Crop { get; }

    /// <summary>Carga desde bytes (JPEG, PNG, WebP o BMP detectados por contenido).</summary>
    Result Load(ReadOnlySpan<byte> data);

    /// <summary>Carga un fichero de imagen del disco.</summary>
    Result LoadFile(string path);

    void ResetCrop();

    /// <summary>Zoom del recorte; el ancla va de 0 a 1 dentro de él. Factor menor que 1 = acercar.</summary>
    void ZoomCrop(float factor, float anchorX = 0.5f, float anchorY = 0.5f);

    void PanCrop(float dxSourcePx, float dySourcePx);

    void RotateClockwise();

    void RotateCounterClockwise();

    void FlipHorizontal();

    /// <summary>Textura de la imagen completa (reducida) para la vista previa. Hilo principal.</summary>
    TTexture? CreatePreviewTexture(int maxSize = 1024);

    /// <summary>Recorta, reduce hasta <paramref name="maxOutputSize"/> px de lado y codifica, listo para <see cref="IMetadataEditor"/>.</summary>
    Result<ArtworkEdit> Export(int maxOutputSize = 1000);
}

/// <summary>Crea editores de carátula: cada pantalla de edición usa el suyo y lo libera al cerrarse.</summary>
public interface IArtworkEditorFactory<out TTexture> where TTexture : class
{
    IArtworkEditor<TTexture> Create();
}
