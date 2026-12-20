using System;
using System.IO;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Audio;

/// <summary>
/// Decodificador streaming de formatos no nativos (FLAC). Produce PCM float entrelazado.
/// Se usa desde un hilo de decodificación dedicado que alimenta un <c>RingBuffer&lt;float&gt;</c>.
/// </summary>
public interface IAudioDecoder : IDisposable
{
    AudioFormat Format { get; }

    int SampleRate { get; }

    int Channels { get; }

    /// <summary>Total de frames (muestras por canal); -1 si se desconoce.</summary>
    long TotalFrames { get; }

    long PositionFrames { get; }

    /// <summary>Abre el flujo y valida cabeceras. Nunca lanza por datos corruptos: devuelve error.</summary>
    Result Open(Stream stream, bool leaveOpen);

    /// <summary>
    /// Decodifica hasta llenar <paramref name="interleaved"/> (múltiplo de <see cref="Channels"/>).
    /// Zero-GC.
    /// </summary>
    /// <returns>Muestras escritas; 0 = fin de flujo; negativo = error (ver <see cref="LastError"/>).</returns>
    int Read(Span<float> interleaved);

    Result SeekToFrame(long frame);

    ErrorCode LastError { get; }
}

/// <summary>Crea decodificadores por formato.</summary>
public interface IAudioDecoderFactory
{
    bool Supports(AudioFormat format);

    IAudioDecoder? Create(AudioFormat format);
}
