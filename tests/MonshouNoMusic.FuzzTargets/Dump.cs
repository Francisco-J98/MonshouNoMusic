using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;

namespace MonshouNoMusic.FuzzTargets;

/// <summary>Volcados que <c>tests/Differential/differential.py</c> compara con programas de referencia.</summary>
public static class Dump
{
    /// <summary>Decodifica un FLAC a <c>float32</c> y comprueba los saltos contra la lectura lineal.</summary>
    public static string Pcm(string path, string outputPath)
    {
        using var decoder = new FlacDecoder();
        Result opened = decoder.Open(File.OpenRead(path), leaveOpen: false);
        if (opened.IsFailure)
        {
            return JsonSerializer.Serialize(new { file = Path.GetFileName(path), error = opened.Error.ToString() });
        }

        var samples = new List<float>();
        float[] buffer = new float[5000 * decoder.Channels];
        int n;
        while ((n = decoder.Read(buffer)) > 0)
        {
            samples.AddRange(buffer.AsSpan(0, n));
        }

        int corrupt = decoder.CorruptFrameCount;
        ReadOnlySpan<float> all = CollectionsMarshal.AsSpan(samples);
        File.WriteAllBytes(outputPath, MemoryMarshal.AsBytes(all).ToArray());

        int channels = decoder.Channels;
        long frames = all.Length / channels;
        var badSeeks = new List<long>();
        var random = new Random(1);
        for (int i = 0; i < 24 && frames > 0; i++)
        {
            long target = i switch { 0 => 0, 1 => frames - 1, _ => random.NextInt64(frames) };
            if (decoder.SeekToFrame(target).IsFailure)
            {
                badSeeks.Add(target);
                continue;
            }

            int want = (int)Math.Min(64, frames - target) * channels;
            int got = decoder.Read(buffer.AsSpan(0, want));
            if (got != want || !buffer.AsSpan(0, want).SequenceEqual(all.Slice((int)target * channels, want)))
            {
                badSeeks.Add(target);
            }
        }

        return JsonSerializer.Serialize(new { file = Path.GetFileName(path), channels, bits = decoder.BitsPerSample, rate = decoder.SampleRate, frames, corrupt, badSeeks });
    }

    /// <summary>Lo que lee la aplicación de un fichero, en JSON.</summary>
    public static string Tags(string path)
    {
        var reader = new BasicMetadataReader();
        Result<MetadataReadResult> r = reader.Read(path, default);
        string file = Path.GetFileName(path);
        if (r.IsFailure)
        {
            return JsonSerializer.Serialize(new { file, error = r.Error.ToString() });
        }

        string? art = null;
        Result<ArtworkData> picture = reader.ReadArtwork(path, default);
        if (picture.IsSuccess)
        {
            art = Convert.ToHexStringLower(SHA256.HashData(picture.Value.Buffer.AsSpan(0, picture.Value.Length)));
            ArrayPool<byte>.Shared.Return(picture.Value.Buffer);
        }

        AudioProperties a = r.Value!.Audio;
        ReplayGainInfo g = r.Value.ReplayGain;
        return JsonSerializer.Serialize(new
        {
            file,
            format = a.Format.ToString(),
            seconds = a.Duration.TotalSeconds,
            rate = a.SampleRate,
            channels = a.Channels,
            bits = a.BitsPerSample,
            tags = r.Value.Metadata,
            gain = g.HasTrackGain ? g.TrackGainDb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : null,
            art,
        });
    }

    /// <summary>Escribe <paramref name="metadata"/> (y carátula opcional) con el escritor de la aplicación.</summary>
    public static string Write(string path, string outputPath, TrackMetadata metadata, byte[]? artwork)
    {
        ArtworkEdit edit = artwork is null ? ArtworkEdit.Keep : ArtworkEdit.Replace(artwork, ArtworkMimeType.Jpeg, 0, 0);
        byte[]? written = Targets.WriteTags(File.ReadAllBytes(path), metadata, edit);
        if (written is null)
        {
            return JsonSerializer.Serialize(new { file = Path.GetFileName(path), error = "rechazado" });
        }

        File.WriteAllBytes(outputPath, written);
        return Tags(outputPath);
    }

    /// <summary>
    /// Corrige los CRC de las tramas que el decodificador sin CRC acepta: convierte una entrada del fuzzer en un
    /// FLAC que los decodificadores de referencia pueden juzgar. El MD5 se pone a cero ("desconocido").
    /// </summary>
    public static bool Restamp(string path, string outputPath)
    {
        byte[] data = File.ReadAllBytes(path);
        byte[] fixedData = (byte[])data.Clone();
        var frames = new List<(long Offset, int Header, int Crc)>();
        using var decoder = new FlacDecoder { FrameAccepted = (o, h, c) => frames.Add((o, h, c)) };
        if (decoder.Open(new MemoryStream(data, writable: false), leaveOpen: false).IsFailure)
        {
            return false;
        }

        float[] buffer = new float[8192 * decoder.Channels];
        for (int i = 0; i < 4096 && decoder.Read(buffer) > 0; i++)
        {
        }

        foreach ((long offset, int header, int crc) in frames)
        {
            Span<byte> frame = fixedData.AsSpan((int)offset);
            frame[header] = FlacCrc.Crc8(frame[..header]);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(frame[crc..], FlacCrc.Crc16(frame[..crc]));
        }

        if (frames.Count == 0)
        {
            return false;
        }

        if (data.AsSpan(0, 4).SequenceEqual("fLaC"u8) && (data[4] & 0x7F) == 0)
        {
            fixedData.AsSpan(8 + 18, 16).Clear();
        }

        File.WriteAllBytes(outputPath, fixedData);
        return true;
    }
}
