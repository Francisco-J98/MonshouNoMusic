using System;
using System.IO;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.Platform.GodotEngine.Artwork;

/// <summary>Formato de salida de la carátula editada.</summary>
public enum ArtworkOutputFormat : byte
{
    /// <summary>JPEG (recomendado: compatible con todos los reproductores y tamaño reducido).</summary>
    Jpeg = 0,
    /// <summary>PNG sin pérdidas (más grande; útil para ilustraciones con transparencia).</summary>
    Png = 1,
}

/// <summary>
/// Editor/recortador de carátulas: carga una imagen (carátula embebida o fichero elegido por el
/// usuario), permite rotar, voltear, hacer zoom y desplazar un recorte cuadrado, y exporta un
/// JPEG/PNG listo para <see cref="ArtworkEdit.Replace"/>. Las operaciones de imagen son de CPU
/// (<see cref="Image"/>) y pueden ejecutarse fuera del hilo principal; solo
/// <see cref="CreatePreviewTexture"/> debe llamarse desde el hilo principal.
/// </summary>
public sealed class ArtworkEditor : IArtworkEditor<ImageTexture>
{
    public const int DefaultOutputSize = 1000;
    public const int MaxSourceDimension = 8192;
    public const long MaxSourceBytes = 32L << 20;

    private Image? _image;

    public bool IsLoaded => _image is not null;

    public int SourceWidth => _image?.GetWidth() ?? 0;

    public int SourceHeight => _image?.GetHeight() ?? 0;

    /// <summary>Recorte actual en píxeles de origen (siempre válido tras cargar).</summary>
    public CropRegion Crop { get; private set; }

    /// <summary>Cambia el recorte (se restringe a la imagen).</summary>
    public void SetCrop(CropRegion region) => Crop = ArtworkCropMath.Clamp(region, SourceWidth, SourceHeight);

    public void ResetCrop() => Crop = ArtworkCropMath.FitSquare(SourceWidth, SourceHeight);

    public void ZoomCrop(float factor, float anchorX = 0.5f, float anchorY = 0.5f) =>
        Crop = ArtworkCropMath.Zoom(Crop, factor, anchorX, anchorY, SourceWidth, SourceHeight);

    public void PanCrop(float dxSourcePx, float dySourcePx) =>
        Crop = ArtworkCropMath.Pan(Crop, dxSourcePx, dySourcePx, SourceWidth, SourceHeight);

    /// <summary>Carga desde bytes (JPEG, PNG, WebP o BMP detectados por contenido).</summary>
    public Result Load(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > MaxSourceBytes)
        {
            return Result.Fail(ErrorCode.ArtworkInvalid, "empty or too large");
        }

        ArtworkMimeType mime = ImageProbe.Detect(data, out int w, out int h);
        if (mime != ArtworkMimeType.Unknown && !ImageProbe.IsSafeToDecode(w, h))
        {
            return Result.Fail(ErrorCode.ArtworkInvalid, "dimensions too large");
        }

        var image = new Image();
        Error error = mime switch
        {
            ArtworkMimeType.Jpeg => image.LoadJpgFromBuffer(data),
            ArtworkMimeType.Png => image.LoadPngFromBuffer(data),
            ArtworkMimeType.WebP => image.LoadWebpFromBuffer(data),
            ArtworkMimeType.Bmp => image.LoadBmpFromBuffer(data),
            _ => Error.FileUnrecognized,
        };

        if (error != Error.Ok || image.IsEmpty() || image.GetWidth() > MaxSourceDimension || image.GetHeight() > MaxSourceDimension)
        {
            image.Dispose();
            return Result.Fail(ErrorCode.ArtworkInvalid, error.ToString());
        }

        if (image.IsCompressed())
        {
            image.Decompress();
        }

        if (image.GetFormat() is not (Image.Format.Rgb8 or Image.Format.Rgba8))
        {
            image.Convert(image.DetectAlpha() == Image.AlphaMode.None ? Image.Format.Rgb8 : Image.Format.Rgba8);
        }

        _image?.Dispose();
        _image = image;
        ResetCrop();
        return Result.Ok;
    }

    /// <summary>Carga un fichero de imagen del disco (elegido por el usuario).</summary>
    public Result LoadFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return Result.Fail(ErrorCode.FileNotFound, path);
            }

            if (info.Length > MaxSourceBytes)
            {
                return Result.Fail(ErrorCode.ArtworkInvalid, "too large");
            }

            return Load(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (Utils.IO.AtomicFile.IsIoException(ex))
        {
            return Result.Fail(Utils.IO.AtomicFile.MapException(ex), ex.Message);
        }
    }

    public void RotateClockwise()
    {
        if (_image is null)
        {
            return;
        }

        CropRegion region = ArtworkCropMath.RotateClockwise(Crop, SourceWidth, SourceHeight);
        _image.Rotate90(ClockDirection.Clockwise);
        Crop = ArtworkCropMath.Clamp(region, SourceWidth, SourceHeight);
    }

    public void RotateCounterClockwise()
    {
        if (_image is null)
        {
            return;
        }

        CropRegion region = ArtworkCropMath.RotateCounterClockwise(Crop, SourceWidth, SourceHeight);
        _image.Rotate90(ClockDirection.Counterclockwise);
        Crop = ArtworkCropMath.Clamp(region, SourceWidth, SourceHeight);
    }

    public void FlipHorizontal()
    {
        if (_image is null)
        {
            return;
        }

        CropRegion region = ArtworkCropMath.FlipHorizontal(Crop, SourceWidth, SourceHeight);
        _image.FlipX();
        Crop = region;
    }

    /// <summary>Textura de la imagen completa (reducida) para mostrar bajo el marco de recorte. Hilo principal.</summary>
    public ImageTexture? CreatePreviewTexture(int maxSize = 1024)
    {
        if (_image is null)
        {
            return null;
        }

        Image preview = (Image)_image.Duplicate();
        int w = preview.GetWidth();
        int h = preview.GetHeight();
        int longest = Math.Max(w, h);
        if (longest > maxSize && maxSize > 0)
        {
            float scale = (float)maxSize / longest;
            preview.Resize(Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)), Image.Interpolation.Bilinear);
        }

        ImageTexture texture = ImageTexture.CreateFromImage(preview);
        preview.Dispose();
        return texture;
    }

    /// <inheritdoc/>
    public Result<ArtworkEdit> Export(int maxOutputSize = DefaultOutputSize) => Export(maxOutputSize, ArtworkOutputFormat.Jpeg);

    /// <summary>
    /// Recorta, escala (solo reduce, con Lanczos) y codifica. El resultado se pasa a
    /// <c>IMetadataEditor.SaveAsync</c> como <see cref="ArtworkEdit"/>.
    /// </summary>
    public Result<ArtworkEdit> Export(int maxOutputSize, ArtworkOutputFormat format, float jpegQuality = 0.9f)
    {
        if (_image is null || Crop.IsEmpty)
        {
            return Result<ArtworkEdit>.Fail(ErrorCode.InvalidState, "no image");
        }

        var rect = new Rect2I(
            (int)MathF.Round(Crop.X),
            (int)MathF.Round(Crop.Y),
            Math.Min((int)MathF.Round(Crop.Size), SourceWidth),
            Math.Min((int)MathF.Round(Crop.Size), SourceHeight));
        rect.Size = new Vector2I(Math.Min(rect.Size.X, SourceWidth - rect.Position.X), Math.Min(rect.Size.Y, SourceHeight - rect.Position.Y));
        int side = Math.Min(rect.Size.X, rect.Size.Y);
        rect.Size = new Vector2I(side, side);

        using Image region = _image.GetRegion(rect);
        int output = ArtworkCropMath.OutputSize(Crop, maxOutputSize);
        if (output != side)
        {
            region.Resize(output, output, Image.Interpolation.Lanczos);
        }

        byte[] bytes;
        ArtworkMimeType mime;
        if (format == ArtworkOutputFormat.Png)
        {
            bytes = region.SavePngToBuffer();
            mime = ArtworkMimeType.Png;
        }
        else
        {
            if (region.GetFormat() != Image.Format.Rgb8)
            {
                region.Convert(Image.Format.Rgb8);
            }

            bytes = region.SaveJpgToBuffer(Math.Clamp(jpegQuality, 0.5f, 1f));
            mime = ArtworkMimeType.Jpeg;
        }

        if (bytes.Length == 0)
        {
            return Result<ArtworkEdit>.Fail(ErrorCode.ArtworkInvalid, "encoder failed");
        }

        return Result<ArtworkEdit>.Ok(ArtworkEdit.Replace(bytes, mime, output, output));
    }

    public void Dispose()
    {
        _image?.Dispose();
        _image = null;
    }
}

/// <summary>Fábrica de <see cref="ArtworkEditor"/> para la interfaz.</summary>
public sealed class ArtworkEditorFactory : IArtworkEditorFactory<ImageTexture>
{
    public IArtworkEditor<ImageTexture> Create() => new ArtworkEditor();
}
