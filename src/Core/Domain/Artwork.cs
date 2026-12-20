using System;

namespace MonshouNoMusic.Core.Domain;

public enum ArtworkMimeType : byte
{
    Unknown = 0,
    Jpeg = 1,
    Png = 2,
    WebP = 3,
    Bmp = 4,
}

/// <summary>
/// Datos crudos de una carátula (embebida o <c>cover.jpg</c> de carpeta). El buffer puede provenir
/// de un <see cref="System.Buffers.ArrayPool{T}"/>: <see cref="Length"/> delimita los bytes válidos.
/// </summary>
public readonly record struct ArtworkData(ArtworkKey Key, ArtworkMimeType MimeType, byte[] Buffer, int Length, int Width, int Height)
{
    public ReadOnlySpan<byte> Bytes => Buffer.AsSpan(0, Length);

    public bool IsEmpty => Length == 0;
}
