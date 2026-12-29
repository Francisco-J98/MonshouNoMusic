using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.Hashing;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>
/// Lector de metadatos para el escáner (FLAC, Ogg Vorbis, WAV, MP3). Detecta el formato por
/// contenido, lee tags + propiedades técnicas + ReplayGain y nunca lanza ante ficheros corruptos.
/// Thread-safe y sin estado: se usa en paralelo desde los workers del escáner.
/// La escritura de tags está en <c>Metadata/Writing</c> y la caché de carátulas en <c>Metadata/Artwork</c>.
/// </summary>
public sealed class BasicMetadataReader : IMetadataReader
{

    public bool CanRead(AudioFormat format) => format is AudioFormat.Flac or AudioFormat.OggVorbis or AudioFormat.Wav or AudioFormat.Mp3;

    public Result<MetadataReadResult> Read(string filePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return Result<MetadataReadResult>.Fail(ErrorCode.InvalidArgument, "path");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Result<MetadataReadResult>.Fail(ErrorCode.Cancelled);
        }

        try
        {
            using FileStream stream = MetadataStream.OpenRead(filePath);
            if (stream.Length < SafeFileProbe.MinimumAudioFileLength)
            {
                return Result<MetadataReadResult>.Fail(ErrorCode.TruncatedFile, filePath);
            }

            AudioFormat format = DetectAndPosition(stream, out long contentStart);
            if (format == AudioFormat.Unknown)
            {
                return Result<MetadataReadResult>.Fail(ErrorCode.UnsupportedFormat, filePath);
            }

            var tags = new TagAccumulator();
            stream.Position = format == AudioFormat.Mp3 ? 0 : contentStart;
            bool ok;
            AudioProperties audio;
            switch (format)
            {
                case AudioFormat.Flac:
                    ok = FlacMetadataParser.Read(stream, tags, out audio);
                    if (contentStart > 0 && tags.Title.Length == 0 && tags.Artist.Length == 0 && tags.Album.Length == 0)
                    {
                        // FLAC con ID3v2 antepuesto (no estándar pero frecuente): solo cuenta si no hay etiquetas
                        // propias, que son las que editan los demás programas; si no, se verían datos viejos.
                        stream.Position = 0;
                        Id3v2Parser.Read(stream, tags, readPictures: false);
                    }

                    break;
                case AudioFormat.OggVorbis:
                    ok = OggVorbisParser.Read(stream, tags, out audio);
                    break;
                case AudioFormat.Wav:
                    ok = WavMetadataParser.Read(stream, tags, out audio);
                    break;
                default:
                    ok = Mp3MetadataParser.Read(stream, tags, out audio);
                    break;
            }

            if (!ok)
            {
                return Result<MetadataReadResult>.Fail(ErrorCode.CorruptFile, filePath);
            }

            if (tags.Title.Length == 0)
            {
                tags.Title = Path.GetFileNameWithoutExtension(filePath);
            }

            return Result<MetadataReadResult>.Ok(new MetadataReadResult(tags.ToMetadata(), audio, tags.ToReplayGain(), tags.HasArtwork));
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex) || ex is EndOfStreamException or DecoderFallbackException)
        {
            return Result<MetadataReadResult>.Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }

    public Result<ArtworkData> ReadArtwork(string filePath, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result<ArtworkData>.Fail(ErrorCode.Cancelled);
        }

        try
        {
            using (FileStream stream = MetadataStream.OpenRead(filePath))
            {
                AudioFormat format = DetectAndPosition(stream, out long contentStart);
                Result<ArtworkData> embedded = format switch
                {
                    AudioFormat.Flac => FromLocation(stream, SeekAndFind(stream, contentStart, static s => FlacMetadataParser.FindPicture(s))),
                    AudioFormat.Mp3 => FromLocation(stream, SeekAndFind(stream, 0, static s => Id3v2Parser.FindPicture(s))),
                    AudioFormat.OggVorbis => ReadOggPicture(stream),
                    AudioFormat.Wav => FromLocation(stream, FindWavPicture(stream)),
                    _ => Result<ArtworkData>.Fail(ErrorCode.NotSupported),
                };

                if (embedded.IsSuccess)
                {
                    return embedded;
                }
            }

            return ReadFolderCover(filePath);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex) || ex is EndOfStreamException or FormatException)
        {
            return Result<ArtworkData>.Fail(AtomicFile.MapException(ex), ex.Message);
        }
    }

    /// <summary>Detecta el formato por contenido y devuelve el offset del contenido tras un posible ID3v2.</summary>
    internal static AudioFormat DetectAndPosition(FileStream stream, out long contentStart)
    {
        contentStart = 0;
        Span<byte> header = stackalloc byte[AudioFormatSniffer.RecommendedHeaderLength];
        int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        AudioFormat format = AudioFormatSniffer.Detect(header[..read], out int id3Length);
        if (id3Length > 0 && id3Length < stream.Length)
        {
            stream.Position = id3Length;
            read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            AudioFormat inner = AudioFormatSniffer.Detect(header[..read], out _);
            if (inner == AudioFormat.Flac)
            {
                contentStart = id3Length;
                return inner;
            }

            return AudioFormat.Mp3;
        }

        return format;
    }

    /// <summary>Carátula dentro del chunk <c>id3 </c> de un WAV (la que escribe el editor de la Fase 3).</summary>
    private static PictureLocation FindWavPicture(Stream stream)
    {
        stream.Position = 12;
        Span<byte> chunk = stackalloc byte[8];
        for (int i = 0; i < WavMetadataParser.MaxChunks && MetadataStream.ReadExactly(stream, chunk); i++)
        {
            uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long start = stream.Position;
            if ((chunk[..4].SequenceEqual("id3 "u8) || chunk[..4].SequenceEqual("ID3 "u8)) && size > 10)
            {
                return Id3v2Parser.FindPicture(stream);
            }

            if (!MetadataStream.Skip(stream, (long)size + (size & 1)) || stream.Position != start + size + (size & 1))
            {
                break;
            }
        }

        return default;
    }

    private static PictureLocation SeekAndFind(Stream stream, long position, Func<Stream, PictureLocation> finder)
    {
        stream.Position = position;
        return finder(stream);
    }

    private static Result<ArtworkData> FromLocation(Stream stream, PictureLocation location)
    {
        if (!location.IsValid || location.Offset + location.Length > stream.Length)
        {
            return Result<ArtworkData>.Fail(ErrorCode.FileNotFound, "no embedded artwork");
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(location.Length);
        stream.Position = location.Offset;
        if (!MetadataStream.ReadExactly(stream, buffer.AsSpan(0, location.Length)))
        {
            ArrayPool<byte>.Shared.Return(buffer);
            return Result<ArtworkData>.Fail(ErrorCode.TruncatedFile);
        }

        return Finish(buffer, location.Length);
    }

    private static Result<ArtworkData> ReadOggPicture(Stream stream)
    {
        stream.Position = 0;
        byte[]? packet = OggVorbisParser.ReadCommentPacket(stream, out int length);
        if (packet is null)
        {
            return Result<ArtworkData>.Fail(ErrorCode.FileNotFound, "no comment packet");
        }

        try
        {
            ReadOnlySpan<byte> base64 = FindVorbisPicture(packet.AsSpan(0, length));
            if (base64.IsEmpty)
            {
                return Result<ArtworkData>.Fail(ErrorCode.FileNotFound, "no picture");
            }

            byte[] decoded = ArrayPool<byte>.Shared.Rent(base64.Length);
            try
            {
                if (System.Buffers.Text.Base64.DecodeFromUtf8(base64, decoded, out _, out int written) != OperationStatus.Done)
                {
                    return Result<ArtworkData>.Fail(ErrorCode.ArtworkInvalid);
                }

                using var memory = new MemoryStream(decoded, 0, written, writable: false);
                PictureLocation location = FlacMetadataParser.ParsePictureHeader(memory, written);
                return FromLocation(memory, location);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(decoded);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }

    /// <summary>Base64 de la portada frontal (tipo 3) o, si no hay, de la primera imagen, como en FLAC y MP3.</summary>
    private static ReadOnlySpan<byte> FindVorbisPicture(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> name = "METADATA_BLOCK_PICTURE"u8;
        ReadOnlySpan<byte> first = default;
        Span<byte> pictureType = stackalloc byte[6];
        if (data.Length < 8)
        {
            return default;
        }

        int pos = 4 + (int)Math.Min(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data), (uint)data.Length);
        if (pos + 4 > data.Length)
        {
            return default;
        }

        uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        for (uint i = 0; i < count && pos + 4 <= data.Length; i++)
        {
            uint len = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            if (len > data.Length - pos)
            {
                break;
            }

            ReadOnlySpan<byte> entry = data.Slice(pos, (int)len);
            pos += (int)len;
            if (entry.Length > name.Length && entry[name.Length] == (byte)'=' && Ascii.EqualsIgnoreCase(entry[..name.Length], name))
            {
                ReadOnlySpan<byte> picture = entry[(name.Length + 1)..];
                if (picture.Length >= 8 &&
                    System.Buffers.Text.Base64.DecodeFromUtf8(picture[..8], pictureType, out _, out int n) == OperationStatus.Done &&
                    n >= 4 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(pictureType) == 3)
                {
                    return picture;
                }

                if (first.IsEmpty)
                {
                    first = picture;
                }
            }
        }

        return first;
    }

    private static Result<ArtworkData> ReadFolderCover(string filePath)
    {
        string? directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(directory))
        {
            return Result<ArtworkData>.Fail(ErrorCode.FileNotFound);
        }

        foreach (string name in FolderArtwork.Names)
        {
            foreach (string extension in FolderArtwork.Extensions)
            {
                string candidate = Path.Join(directory, name + extension);
                // El tamaño se mira antes de abrir: una tubería con nombre mide 0 y abrirla bloquearía el hilo.
                if (new FileInfo(candidate) is not { Exists: true, Length: > 0 })
                {
                    continue;
                }

                using FileStream stream = MetadataStream.OpenRead(candidate);
                if (stream.Length is <= 0 or > MetadataStream.MaxPicturePayload)
                {
                    continue;
                }

                Result<ArtworkData> result = FromLocation(stream, new PictureLocation(0, (int)stream.Length, 3, ArtworkMimeType.Unknown, 0, 0));
                if (result.IsSuccess)
                {
                    return result;
                }
            }
        }

        return Result<ArtworkData>.Fail(ErrorCode.FileNotFound, "no artwork");
    }

    private static Result<ArtworkData> Finish(byte[] buffer, int length)
    {
        ReadOnlySpan<byte> bytes = buffer.AsSpan(0, length);
        ArtworkMimeType mime = ImageProbe.Detect(bytes, out int width, out int height);
        if (mime == ArtworkMimeType.Unknown || !ImageProbe.IsSafeToDecode(width, height))
        {
            ArrayPool<byte>.Shared.Return(buffer);
            return Result<ArtworkData>.Fail(ErrorCode.ArtworkInvalid);
        }

        var key = new ArtworkKey(Fnv1a64.Hash(bytes) | 1UL);
        return Result<ArtworkData>.Ok(new ArtworkData(key, mime, buffer, length, width, height));
    }
}
