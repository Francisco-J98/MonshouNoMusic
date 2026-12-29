using System;
using System.Buffers.Binary;
using System.IO;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Utils.IO;

/// <summary>
/// Detección de formato por <b>contenido</b> (bytes mágicos), no por extensión: protege frente a
/// ficheros renombrados, truncados o corruptos antes de entregarlos a un decodificador.
/// </summary>
public static class AudioFormatSniffer
{
    /// <summary>Bytes mínimos recomendados de cabecera para detectar.</summary>
    public const int RecommendedHeaderLength = 64;

    /// <summary>Tamaño de la cabecera ID3v2 (10 bytes).</summary>
    private const int Id3HeaderLength = 10;

    /// <summary>
    /// Detecta el formato a partir de la cabecera. Si empieza por ID3v2 devuelve
    /// <paramref name="id3TagLength"/> &gt; 0 para que el llamador lea los bytes posteriores
    /// (MP3 o FLAC con ID3 antepuesto).
    /// </summary>
    public static AudioFormat Detect(ReadOnlySpan<byte> header, out int id3TagLength)
    {
        id3TagLength = 0;
        if (header.Length < 4)
        {
            return AudioFormat.Unknown;
        }

        if (TryGetId3v2Length(header, out int id3Length))
        {
            id3TagLength = id3Length;
            ReadOnlySpan<byte> after = id3Length < header.Length ? header[id3Length..] : default;
            AudioFormat inner = DetectRaw(after);
            // Con ID3 delante y sin más datos visibles, lo más probable es MP3.
            return inner == AudioFormat.Unknown && after.IsEmpty ? AudioFormat.Mp3 : inner;
        }

        return DetectRaw(header);
    }

    /// <summary>Lee la cabecera del fichero y detecta el formato. Nunca lanza.</summary>
    public static AudioFormat DetectFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            Span<byte> header = stackalloc byte[RecommendedHeaderLength];
            int read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            AudioFormat format = Detect(header[..read], out int id3Length);
            if (id3Length > 0 && id3Length < fs.Length)
            {
                fs.Seek(id3Length, SeekOrigin.Begin);
                read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
                AudioFormat inner = DetectRaw(header[..read]);
                if (inner != AudioFormat.Unknown)
                {
                    format = inner;
                }
            }

            return format;
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return AudioFormat.Unknown;
        }
    }

    /// <summary>Formato esperado según extensión (solo como pista; prevalece el contenido).</summary>
    public static AudioFormat FromExtension(ReadOnlySpan<char> extension)
    {
        if (extension.StartsWith('.'))
        {
            extension = extension[1..];
        }

        if (extension.Equals("mp3", StringComparison.OrdinalIgnoreCase))
        {
            return AudioFormat.Mp3;
        }

        if (extension.Equals("ogg", StringComparison.OrdinalIgnoreCase) || extension.Equals("oga", StringComparison.OrdinalIgnoreCase))
        {
            return AudioFormat.OggVorbis;
        }

        if (extension.Equals("wav", StringComparison.OrdinalIgnoreCase) || extension.Equals("wave", StringComparison.OrdinalIgnoreCase))
        {
            return AudioFormat.Wav;
        }

        if (extension.Equals("flac", StringComparison.OrdinalIgnoreCase))
        {
            return AudioFormat.Flac;
        }

        return AudioFormat.Unknown;
    }

    /// <summary>Indica si la extensión pertenece a un formato soportado (filtro rápido del escáner).</summary>
    public static bool IsSupportedExtension(ReadOnlySpan<char> extension) => FromExtension(extension) != AudioFormat.Unknown;

    /// <summary>Valida y calcula la longitud total de una etiqueta ID3v2 (cabecera + cuerpo + footer).</summary>
    public static bool TryGetId3v2Length(ReadOnlySpan<byte> header, out int totalLength)
    {
        totalLength = 0;
        if (header.Length < Id3HeaderLength || header[0] != 'I' || header[1] != 'D' || header[2] != '3')
        {
            return false;
        }

        byte major = header[3];
        if (major is < 2 or > 4 || header[4] == 0xFF)
        {
            return false;
        }

        // Tamaño "synchsafe": 4 bytes de 7 bits.
        int size = 0;
        for (int i = 6; i < 10; i++)
        {
            byte b = header[i];
            if ((b & 0x80) != 0)
            {
                return false;
            }

            size = (size << 7) | b;
        }

        bool hasFooter = major == 4 && (header[5] & 0x10) != 0;
        totalLength = Id3HeaderLength + size + (hasFooter ? Id3HeaderLength : 0);
        return true;
    }

    private static AudioFormat DetectRaw(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return AudioFormat.Unknown;
        }

        if (data.StartsWith("fLaC"u8))
        {
            return AudioFormat.Flac;
        }

        if (data.StartsWith("OggS"u8))
        {
            // Página Ogg: el primer paquete empieza tras la tabla de segmentos.
            if (data.Length >= 27)
            {
                int segments = data[26];
                int packetStart = 27 + segments;
                if (data.Length >= packetStart + 7)
                {
                    ReadOnlySpan<byte> packet = data[packetStart..];
                    if (packet[0] == 0x01 && packet[1..7].SequenceEqual("vorbis"u8))
                    {
                        return AudioFormat.OggVorbis;
                    }

                    if (packet.StartsWith("fLaC"u8) || (packet[0] == 0x7F && packet[1..5].SequenceEqual("FLAC"u8)))
                    {
                        return AudioFormat.Unknown; // Ogg-FLAC: no soportado por el pipeline.
                    }

                    if (packet.StartsWith("OpusHead"u8))
                    {
                        return AudioFormat.Unknown; // Opus: fuera del alcance actual.
                    }
                }
            }

            return AudioFormat.OggVorbis;
        }

        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            return AudioFormat.Wav;
        }

        if (IsMpegAudioFrameHeader(data))
        {
            return AudioFormat.Mp3;
        }

        return AudioFormat.Unknown;
    }

    /// <summary>Comprueba una cabecera de trama MPEG Audio Layer III válida.</summary>
    public static bool IsMpegAudioFrameHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return false;
        }

        uint h = BinaryPrimitives.ReadUInt32BigEndian(data);
        if ((h & 0xFFE00000) != 0xFFE00000)
        {
            return false; // sync de 11 bits
        }

        uint version = (h >> 19) & 0x3;   // 01 = reservado
        uint layer = (h >> 17) & 0x3;     // 01 = Layer III
        uint bitrate = (h >> 12) & 0xF;   // 1111 = inválido
        uint sampleRate = (h >> 10) & 0x3; // 11 = reservado
        return version != 1 && layer == 1 && bitrate != 0xF && sampleRate != 0x3;
    }
}
