using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Genera etiquetas ID3v2.4 (UTF-8, tamaños syncsafe, sin unsynchronisation) conservando los frames
/// existentes que el editor no gestiona. Los frames de v2.3 se convierten a v2.4 (cabecera syncsafe);
/// los obsoletos en v2.4 (TYER/TDAT/TIME/TRDA/TSIZ/RVAD/EQUA) se descartan y TORY pasa a TDOR.
/// Los de v2.2 (iTunes antiguo) pasan a su equivalente de cuatro letras. Los frames comprimidos, cifrados o
/// agrupados y los de v2.2 sin equivalente no se pueden conservar con garantías y se descartan.
/// </summary>
internal static class Id3v2TagBuilder
{
    public const int DefaultPadding = 2048;
    private const int MaxFrames = 4096;
    private const int MaxTagSize = 256 << 20;
    private const int MaxTags = 4;

    /// <summary>Frames de v2.2 cuyo contenido es idéntico en v2.4 (PIC se convierte aparte).</summary>
    private static readonly Dictionary<string, string> FromV22 = new(StringComparer.Ordinal)
    {
        ["TT1"] = "TIT1", ["TT2"] = "TIT2", ["TT3"] = "TIT3", ["TP1"] = "TPE1", ["TP2"] = "TPE2", ["TP3"] = "TPE3", ["TP4"] = "TPE4",
        ["TAL"] = "TALB", ["TCO"] = "TCON", ["TCM"] = "TCOM", ["TYE"] = "TYER", ["TRK"] = "TRCK", ["TPA"] = "TPOS", ["TBP"] = "TBPM",
        ["TKE"] = "TKEY", ["TLA"] = "TLAN", ["TEN"] = "TENC", ["TSS"] = "TSSE", ["TCR"] = "TCOP", ["TPB"] = "TPUB", ["TRC"] = "TSRC",
        ["TXT"] = "TEXT", ["TOA"] = "TOPE", ["TOT"] = "TOAL", ["TLE"] = "TLEN", ["TOR"] = "TORY", ["TCP"] = "TCMP", ["TS2"] = "TSO2",
        ["TSA"] = "TSOA", ["TSC"] = "TSOC", ["TSP"] = "TSOP", ["TST"] = "TSOT", ["TXX"] = "TXXX", ["WXX"] = "WXXX", ["COM"] = "COMM",
        ["ULT"] = "USLT", ["UFI"] = "UFID", ["CNT"] = "PCNT", ["POP"] = "POPM", ["PIC"] = "APIC",
    };

    public readonly record struct Frame(string Id, byte[] Payload);

    /// <summary>
    /// Lee los frames conservables de las etiquetas consecutivas que empiezan en la posición actual (las mismas que
    /// lee <see cref="Mp3MetadataParser"/>). Devuelve lista vacía si no hay etiqueta válida. El stream queda en
    /// posición indeterminada.
    /// </summary>
    public static List<Frame> ReadPreserved(Stream stream, bool keepPictures)
    {
        var frames = new List<Frame>();
        Span<byte> header = stackalloc byte[10];
        long position = stream.Position;
        for (int i = 0; i < MaxTags; i++)
        {
            stream.Position = position;
            if (!MetadataStream.ReadExactly(stream, header) || !Utils.IO.AudioFormatSniffer.TryGetId3v2Length(header, out int total))
            {
                break;
            }

            ReadTag(stream, header, frames, keepPictures);
            position += total;
            if (position >= stream.Length)
            {
                break;
            }
        }

        return frames;
    }

    private static void ReadTag(Stream stream, ReadOnlySpan<byte> header, List<Frame> frames, bool keepPictures)
    {

        int version = header[3];
        byte flags = header[5];
        if (version is < 2 or > 4 || !Id3v2Parser.TryReadSyncSafe(header[6..], out int size) || size <= 0 || size > MaxTagSize)
        {
            return;
        }

        size = (int)Math.Min(size, stream.Length - stream.Position);
        byte[] tag = new byte[size];
        if (!MetadataStream.ReadExactly(stream, tag))
        {
            return;
        }

        int length = size;
        if (version < 4 && (flags & 0x80) != 0)
        {
            length = Id3v2Parser.RemoveUnsynchronisation(tag);
        }

        ReadOnlySpan<byte> data = tag.AsSpan(0, length);
        int pos = 0;
        if ((flags & 0x40) != 0)
        {
            if (version == 2)
            {
                return; // en v2.2 este bit es compresión, que nunca llegó a definirse
            }

            if (data.Length < 4)
            {
                return;
            }

            if (version == 4)
            {
                if (!Id3v2Parser.TryReadSyncSafe(data, out int ext) || ext < 6 || ext > data.Length)
                {
                    return;
                }

                pos = ext;
            }
            else
            {
                uint ext = BinaryPrimitives.ReadUInt32BigEndian(data);
                if (ext > (uint)(data.Length - 4))
                {
                    return;
                }

                pos = 4 + (int)ext;
            }
        }

        int idLength = version == 2 ? 3 : 4;
        int headerLength = version == 2 ? 6 : 10;
        for (int i = 0; i < MaxFrames && pos + headerLength <= data.Length; i++)
        {
            ReadOnlySpan<byte> fh = data.Slice(pos, headerLength);
            if (fh[0] == 0 || !IsValidFrameId(fh[..idLength]))
            {
                break; // relleno o basura
            }

            int frameSize;
            if (version == 2)
            {
                frameSize = (fh[3] << 16) | (fh[4] << 8) | fh[5];
            }
            else if (version == 3 || !Id3v2Parser.TryReadSyncSafe(fh[4..], out frameSize))
            {
                frameSize = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(fh[4..]), int.MaxValue);
            }

            pos += headerLength;
            if (frameSize <= 0 || frameSize > data.Length - pos)
            {
                break;
            }

            string id = Encoding.ASCII.GetString(fh[..idLength]);
            byte format = version == 2 ? (byte)0 : fh[9];
            ReadOnlySpan<byte> payload = data.Slice(pos, frameSize);
            pos += frameSize;

            bool compressed = version == 3 ? (format & 0x80) != 0 : (format & 0x08) != 0;
            bool encrypted = version == 3 ? (format & 0x40) != 0 : (format & 0x04) != 0;
            bool grouped = version == 3 ? (format & 0x20) != 0 : (format & 0x40) != 0;
            if (compressed || encrypted || grouped)
            {
                continue;
            }

            byte[] body;
            if (version == 4 && (format & 0x03) != 0)
            {
                // Data-length indicator y/o unsynchronisation por frame: se normaliza a datos planos.
                ReadOnlySpan<byte> raw = (format & 0x01) != 0 && payload.Length >= 4 ? payload[4..] : payload;
                body = raw.ToArray();
                if ((format & 0x02) != 0)
                {
                    body = body.AsSpan(0, Id3v2Parser.RemoveUnsynchronisation(body)).ToArray();
                }
            }
            else
            {
                body = payload.ToArray();
            }

            if (version == 2)
            {
                if (!FromV22.TryGetValue(id, out string? mapped) || (id == "PIC" && !TryConvertPicture(ref body)))
                {
                    continue;
                }

                id = mapped;
            }

            if (version <= 3)
            {
                if (id is "TYER" or "TDAT" or "TIME" or "TRDA" or "TSIZ" or "RVAD" or "EQUA")
                {
                    continue;
                }

                if (id == "TORY")
                {
                    id = "TDOR";
                }
            }

            if (IsManaged(id, body) || (!keepPictures && id == "APIC"))
            {
                continue;
            }

            frames.Add(new Frame(id, body));
        }
    }

    /// <summary>PIC (formato de tres letras) → APIC (tipo MIME terminado en nulo); el resto es idéntico.</summary>
    private static bool TryConvertPicture(ref byte[] body)
    {
        if (body.Length < 6)
        {
            return false;
        }

        ArtworkMimeType type = ImageProbe.MimeFromName(body.AsSpan(1, 3));
        if (type == ArtworkMimeType.Unknown)
        {
            return false; // "-->" es un enlace a un fichero externo, no una imagen
        }

        byte[] mime = Encoding.ASCII.GetBytes(TagWriteModel.MimeName(type));
        body = [body[0], .. mime, 0, .. body.AsSpan(4)];
        return true;
    }

    /// <summary>Etiqueta completa (cabecera + frames + relleno).</summary>
    public static byte[] Build(TagWriteModel model, List<Frame>? preserved, int padding = DefaultPadding)
    {
        ArgumentNullException.ThrowIfNull(model);
        TrackMetadata m = model.Metadata;
        var frames = new List<Frame>(24);
        AddText(frames, "TIT2", m.Title);
        AddText(frames, "TPE1", m.Artist);
        AddText(frames, "TPE2", m.AlbumArtist);
        AddText(frames, "TALB", m.Album);
        AddText(frames, "TCON", m.Genre);
        AddText(frames, "TCOM", m.Composer);
        AddText(frames, "TDRC", TagWriteModel.YearText(m.Year));
        AddText(frames, "TRCK", TagWriteModel.NumberPair(m.TrackNumber, m.TrackTotal));
        AddText(frames, "TPOS", TagWriteModel.NumberPair(m.DiscNumber, m.DiscTotal));
        AddLanguageText(frames, "COMM", m.Comment);
        AddLanguageText(frames, "USLT", m.Lyrics);
        if (preserved is not null)
        {
            frames.AddRange(preserved);
        }

        if (model.Artwork.Kind == ArtworkEditKind.Replace)
        {
            frames.Add(BuildPicture(model.Artwork));
        }

        long total = padding;
        foreach (Frame f in frames)
        {
            total += 10 + f.Payload.Length;
        }

        if (total > 0x0FFFFFFF)
        {
            throw new TagWriteException(Core.Results.ErrorCode.InvalidArgument, "ID3v2 tag larger than 256 MiB");
        }

        byte[] tag = new byte[10 + total];
        Span<byte> s = tag;
        "ID3"u8.CopyTo(s);
        s[3] = 4;
        s[4] = 0;
        s[5] = 0;
        WriteSyncSafe(s[6..], (int)total);
        int pos = 10;
        foreach (Frame f in frames)
        {
            Encoding.ASCII.GetBytes(f.Id, s[pos..]);
            WriteSyncSafe(s[(pos + 4)..], f.Payload.Length);
            s[pos + 8] = 0;
            s[pos + 9] = 0;
            f.Payload.CopyTo(s[(pos + 10)..]);
            pos += 10 + f.Payload.Length;
        }

        return tag; // el resto ya está a cero (padding)
    }

    private static bool IsManaged(string id, byte[] body)
    {
        switch (id)
        {
            case "TIT2" or "TPE1" or "TPE2" or "TALB" or "TCON" or "TCOM" or "TDRC" or "TRCK" or "TPOS" or "USLT":
                return true;
            case "COMM":
            {
                // Solo el comentario "principal" (descripción vacía o "Comment"); iTunNORM y similares se conservan.
                if (body.Length < 5)
                {
                    return true;
                }

                byte encoding = body[0];
                ReadOnlySpan<byte> afterLanguage = body.AsSpan(4);
                int split = Id3v2Parser.FindTerminator(afterLanguage, encoding, out _);
                string description = split >= 0 ? Id3v2Parser.DecodeText(afterLanguage[..split], encoding) : string.Empty;
                return description.Length == 0 || description.Equals("Comment", StringComparison.OrdinalIgnoreCase);
            }

            case "TXXX":
            {
                if (body.Length < 2)
                {
                    return true;
                }

                byte encoding = body[0];
                int split = Id3v2Parser.FindTerminator(body.AsSpan(1), encoding, out _);
                string description = split >= 0 ? Id3v2Parser.DecodeText(body.AsSpan(1, split), encoding) : string.Empty;
                return ManagedTagKeys.IsManaged(description);
            }

            default:
                return false;
        }
    }

    private static void AddText(List<Frame> frames, string id, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        byte[] payload = new byte[1 + Encoding.UTF8.GetByteCount(value)];
        payload[0] = 3; // UTF-8
        Encoding.UTF8.GetBytes(value, payload.AsSpan(1));
        frames.Add(new Frame(id, payload));
    }

    /// <summary>COMM/USLT: codificación, idioma "eng", descripción vacía terminada en nulo, texto.</summary>
    private static void AddLanguageText(List<Frame> frames, string id, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        byte[] payload = new byte[5 + Encoding.UTF8.GetByteCount(value)];
        payload[0] = 3;
        "eng"u8.CopyTo(payload.AsSpan(1));
        payload[4] = 0;
        Encoding.UTF8.GetBytes(value, payload.AsSpan(5));
        frames.Add(new Frame(id, payload));
    }

    private static Frame BuildPicture(in ArtworkEdit artwork)
    {
        byte[] mime = Encoding.ASCII.GetBytes(TagWriteModel.MimeName(artwork.MimeType));
        ReadOnlySpan<byte> data = artwork.Data.Span;
        byte[] payload = new byte[1 + mime.Length + 1 + 1 + 1 + data.Length];
        payload[0] = 0; // Latin-1 (descripción vacía)
        mime.CopyTo(payload.AsSpan(1));
        int p = 1 + mime.Length;
        payload[p++] = 0;
        payload[p++] = 3; // portada frontal
        payload[p++] = 0; // descripción vacía
        data.CopyTo(payload.AsSpan(p));
        return new Frame("APIC", payload);
    }

    private static bool IsValidFrameId(ReadOnlySpan<byte> id)
    {
        foreach (byte b in id)
        {
            if (!((b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9')))
            {
                return false;
            }
        }

        return true;
    }

    private static void WriteSyncSafe(Span<byte> destination, int value)
    {
        destination[0] = (byte)((value >> 21) & 0x7F);
        destination[1] = (byte)((value >> 14) & 0x7F);
        destination[2] = (byte)((value >> 7) & 0x7F);
        destination[3] = (byte)(value & 0x7F);
    }
}
