using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Petición de escritura ya validada y normalizada que comparten todos los escritores de formato.
/// Los textos llegan saneados (sin caracteres de control ni nulos) desde <see cref="MetadataSanitizer"/>.
/// </summary>
internal sealed class TagWriteModel
{
    /// <summary>Límite de un bloque de metadatos FLAC (longitud de 24 bits).</summary>
    public const int MaxFlacBlockLength = (1 << 24) - 1;

    private TagWriteModel(TrackMetadata metadata, ArtworkEdit artwork, byte[]? pictureBlock)
    {
        Metadata = metadata;
        Artwork = artwork;
        FlacPictureBlock = pictureBlock;
    }

    public TrackMetadata Metadata { get; }

    public ArtworkEdit Artwork { get; }

    /// <summary>Cuerpo de un bloque PICTURE de FLAC (también se usa en Ogg como METADATA_BLOCK_PICTURE).</summary>
    public byte[]? FlacPictureBlock { get; }

    public bool ReplacesPictures => Artwork.Kind != ArtworkEditKind.Keep;

    public static Result<TagWriteModel> Create(TagEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        TrackMetadata metadata = MetadataSanitizer.Sanitize(edit.Metadata);
        ArtworkEdit artwork = edit.Artwork;
        byte[]? block = null;
        if (artwork.Kind == ArtworkEditKind.Replace)
        {
            ReadOnlySpan<byte> data = artwork.Data.Span;
            ArtworkMimeType detected = ImageProbe.Detect(data, out int width, out int height);
            if (detected is not (ArtworkMimeType.Jpeg or ArtworkMimeType.Png))
            {
                return Result<TagWriteModel>.Fail(ErrorCode.ArtworkInvalid, "only JPEG/PNG can be embedded");
            }

            // Se confía en el contenido real, no en lo que declare el llamador.
            artwork = ArtworkEdit.Replace(artwork.Data, detected, width > 0 ? width : artwork.Width, height > 0 ? height : artwork.Height);
            block = BuildFlacPicture(artwork);
            if (block.Length > MaxFlacBlockLength)
            {
                return Result<TagWriteModel>.Fail(ErrorCode.ArtworkInvalid, "artwork larger than 16 MiB");
            }
        }

        return Result<TagWriteModel>.Ok(new TagWriteModel(metadata, artwork, block));
    }

    public static string MimeName(ArtworkMimeType mime) => mime == ArtworkMimeType.Png ? "image/png" : "image/jpeg";

    /// <summary>Formato METADATA_BLOCK_PICTURE (FLAC §8.8): todos los enteros big-endian.</summary>
    private static byte[] BuildFlacPicture(in ArtworkEdit artwork)
    {
        byte[] mime = Encoding.ASCII.GetBytes(MimeName(artwork.MimeType));
        ReadOnlySpan<byte> data = artwork.Data.Span;
        byte[] block = new byte[32 + mime.Length + data.Length];
        Span<byte> s = block;
        BinaryPrimitives.WriteUInt32BigEndian(s, 3); // portada frontal
        BinaryPrimitives.WriteUInt32BigEndian(s[4..], (uint)mime.Length);
        mime.CopyTo(s[8..]);
        int p = 8 + mime.Length;
        BinaryPrimitives.WriteUInt32BigEndian(s[p..], 0); // descripción vacía
        p += 4;
        BinaryPrimitives.WriteUInt32BigEndian(s[p..], (uint)Math.Max(0, artwork.Width));
        BinaryPrimitives.WriteUInt32BigEndian(s[(p + 4)..], (uint)Math.Max(0, artwork.Height));
        BinaryPrimitives.WriteUInt32BigEndian(s[(p + 8)..], 24);
        BinaryPrimitives.WriteUInt32BigEndian(s[(p + 12)..], 0);
        BinaryPrimitives.WriteUInt32BigEndian(s[(p + 16)..], (uint)data.Length);
        data.CopyTo(s[(p + 20)..]);
        return block;
    }

    /// <summary>"n", "n/t" o "0/t" si solo se conoce el total (0 y 0 = vacío).</summary>
    public static string NumberPair(int number, int total)
    {
        if (number <= 0 && total <= 0)
        {
            return string.Empty;
        }

        return total > 0
            ? Math.Max(number, 0).ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture)
            : number.ToString(CultureInfo.InvariantCulture);
    }

    public static string YearText(int year) => year > 0 ? year.ToString(CultureInfo.InvariantCulture) : string.Empty;
}

/// <summary>
/// Claves de estilo Vorbis que gestiona el editor. Cualquier otra clave existente en el fichero
/// (ReplayGain, MusicBrainz, ISRC, etc.) se conserva intacta al reescribir.
/// </summary>
internal static class ManagedTagKeys
{
    public static bool IsManaged(ReadOnlySpan<char> key)
    {
        Span<char> upper = stackalloc char[24];
        if (key.Length > upper.Length)
        {
            return false;
        }

        int n = key.ToUpperInvariant(upper);
        ReadOnlySpan<char> k = upper[..n];
        return k is "TITLE" or "ARTIST" or "ALBUMARTIST" or "ALBUM ARTIST" or "ALBUM_ARTIST" or "ALBUM" or "GENRE" or
            "COMPOSER" or "COMMENT" or "DESCRIPTION" or "LYRICS" or "UNSYNCEDLYRICS" or "DATE" or "YEAR" or
            "TRACKNUMBER" or "TRACKTOTAL" or "TOTALTRACKS" or "DISCNUMBER" or "DISCTOTAL" or "TOTALDISCS";
    }

    public static bool IsPictureKey(ReadOnlySpan<char> key) =>
        key.Equals("METADATA_BLOCK_PICTURE", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("COVERART", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("COVERARTMIME", StringComparison.OrdinalIgnoreCase);
}
