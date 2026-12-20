using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Text;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>
/// Construye un bloque Vorbis Comment (FLAC y Ogg Vorbis). Conserva el vendor y todas las
/// entradas que el editor no gestiona (ReplayGain, MusicBrainz, ISRC…) en su orden original y
/// emite los campos editados con las claves estándar de Xiph.
/// </summary>
internal static class VorbisCommentBuilder
{
    private const string DefaultVendor = "Monshou No Music";
    private const int MaxEntries = 16384;

    /// <summary>Entradas existentes en bruto ("KEY=valor" en UTF-8) y vendor.</summary>
    public sealed class Existing
    {
        public string Vendor { get; set; } = DefaultVendor;

        public List<byte[]> Entries { get; } = [];
    }

    /// <summary>Parsea el cuerpo (sin cabecera de paquete Ogg). Datos corruptos = lo leído hasta el error.</summary>
    public static Existing Parse(ReadOnlySpan<byte> data)
    {
        var existing = new Existing();
        if (data.Length < 8)
        {
            return existing;
        }

        uint vendorLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (vendorLength > data.Length - 8)
        {
            return existing;
        }

        string vendor = Encoding.UTF8.GetString(data.Slice(4, (int)vendorLength));
        if (vendor.Length > 0)
        {
            existing.Vendor = vendor;
        }

        int pos = 4 + (int)vendorLength;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        for (uint i = 0; i < count && i < MaxEntries && pos + 4 <= data.Length; i++)
        {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            if (length > data.Length - pos)
            {
                break;
            }

            existing.Entries.Add(data.Slice(pos, (int)length).ToArray());
            pos += (int)length;
        }

        return existing;
    }

    /// <summary>Serializa el bloque final.</summary>
    /// <remarks>Con <c>includePictures</c> (Ogg) la carátula se añade como METADATA_BLOCK_PICTURE en base64.</remarks>
    public static byte[] Build(Existing? existing, TagWriteModel model, bool includePictures)
    {
        ArgumentNullException.ThrowIfNull(model);
        var entries = new List<byte[]>(32);
        TrackMetadata m = model.Metadata;
        Add(entries, "TITLE", m.Title);
        Add(entries, "ARTIST", m.Artist);
        Add(entries, "ALBUMARTIST", m.AlbumArtist);
        Add(entries, "ALBUM", m.Album);
        Add(entries, "GENRE", m.Genre);
        Add(entries, "COMPOSER", m.Composer);
        Add(entries, "COMMENT", m.Comment);
        Add(entries, "DATE", TagWriteModel.YearText(m.Year));
        if (m.TrackNumber > 0)
        {
            Add(entries, "TRACKNUMBER", TagWriteModel.NumberPair(m.TrackNumber, 0));
            Add(entries, "TRACKTOTAL", m.TrackTotal > 0 ? TagWriteModel.NumberPair(m.TrackTotal, 0) : string.Empty);
        }

        if (m.DiscNumber > 0)
        {
            Add(entries, "DISCNUMBER", TagWriteModel.NumberPair(m.DiscNumber, 0));
            Add(entries, "DISCTOTAL", m.DiscTotal > 0 ? TagWriteModel.NumberPair(m.DiscTotal, 0) : string.Empty);
        }

        Add(entries, "LYRICS", m.Lyrics);

        if (existing is not null)
        {
            foreach (byte[] raw in existing.Entries)
            {
                int eq = Array.IndexOf(raw, (byte)'=');
                if (eq <= 0)
                {
                    continue; // entrada inválida: se descarta
                }

                string key = Encoding.ASCII.GetString(raw, 0, eq);
                if (ManagedTagKeys.IsManaged(key))
                {
                    continue;
                }

                if (ManagedTagKeys.IsPictureKey(key) && (model.ReplacesPictures || !includePictures))
                {
                    continue;
                }

                entries.Add(raw);
            }
        }

        if (includePictures && model.FlacPictureBlock is { } picture)
        {
            entries.Add(BuildBase64Entry("METADATA_BLOCK_PICTURE", picture));
        }

        byte[] vendor = Encoding.UTF8.GetBytes(existing?.Vendor ?? DefaultVendor);
        long total = 8L + vendor.Length;
        foreach (byte[] e in entries)
        {
            total += 4 + e.Length;
        }

        if (total > int.MaxValue / 2)
        {
            throw new InvalidOperationException("Vorbis comment too large.");
        }

        byte[] output = new byte[total];
        Span<byte> s = output;
        BinaryPrimitives.WriteUInt32LittleEndian(s, (uint)vendor.Length);
        vendor.CopyTo(s[4..]);
        int pos = 4 + vendor.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(s[pos..], (uint)entries.Count);
        pos += 4;
        foreach (byte[] e in entries)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(s[pos..], (uint)e.Length);
            e.CopyTo(s[(pos + 4)..]);
            pos += 4 + e.Length;
        }

        return output;
    }

    private static void Add(List<byte[]> entries, string key, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        byte[] bytes = new byte[key.Length + 1 + Encoding.UTF8.GetByteCount(value)];
        Encoding.ASCII.GetBytes(key, bytes);
        bytes[key.Length] = (byte)'=';
        Encoding.UTF8.GetBytes(value, bytes.AsSpan(key.Length + 1));
        entries.Add(bytes);
    }

    private static byte[] BuildBase64Entry(string key, byte[] payload)
    {
        int encodedLength = Base64.GetMaxEncodedToUtf8Length(payload.Length);
        byte[] bytes = new byte[key.Length + 1 + encodedLength];
        Encoding.ASCII.GetBytes(key, bytes);
        bytes[key.Length] = (byte)'=';
        Base64.EncodeToUtf8(payload, bytes.AsSpan(key.Length + 1), out _, out int written);
        return written == encodedLength ? bytes : bytes.AsSpan(0, key.Length + 1 + written).ToArray();
    }
}
