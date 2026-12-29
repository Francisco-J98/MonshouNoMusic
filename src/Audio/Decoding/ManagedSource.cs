using System;
using System.Threading;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Primitives;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Audio.Decoding;

/// <summary>
/// Fuente PCM gestionada: un <see cref="IAudioDecoder"/> que el <see cref="DecodeWorker"/> lee y
/// escribe en un <see cref="RingBuffer{T}"/> estéreo; el hilo de bombeo de audio consume del ring.
/// <para>
/// Protocolo de seek sin bloqueos: el consumidor pone <see cref="SourceState.SeekRequested"/> y deja
/// de leer; el worker vacía el ring (ambos lados detenidos), busca, y vuelve a <see cref="SourceState.Ready"/>.
/// </para>
/// </summary>
public sealed class ManagedSource : IDisposable
{
    private int _state;
    private long _seekTarget;
    private int _endOfStream;
    private int _disposed;

    /// <param name="decoder">Decodificador ya abierto.</param>
    /// <param name="bufferSeconds">Segundos de PCM a mantener decodificados por adelantado.</param>
    /// <param name="outputRate">Frecuencia de salida; si difiere de la del decodificador se remuestrea.</param>
    public ManagedSource(IAudioDecoder decoder, float bufferSeconds, int outputRate)
    {
        Decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
        SampleRate = outputRate > 0 ? outputRate : decoder.SampleRate;
        Resampler = SampleRate != decoder.SampleRate ? new LinearResampler(decoder.SampleRate, SampleRate) : null;
        SourceChannels = decoder.Channels;
        int frames = (int)Math.Max(4096, SampleRate * Math.Clamp(bufferSeconds, 0.5f, 8f));
        Ring = new RingBuffer<float>(frames * 2);
        _state = (int)SourceState.Ready;
    }

    public enum SourceState
    {
        Ready = 0,
        SeekRequested = 1,
        Failed = 2,
    }

    public IAudioDecoder Decoder { get; }

    /// <summary>PCM estéreo entrelazado.</summary>
    public RingBuffer<float> Ring { get; }

    /// <summary>Frecuencia del PCM del ring (puede diferir de la del fichero si se remuestrea).</summary>
    public int SampleRate { get; }

    /// <summary>Remuestreador (null si no hace falta).</summary>
    internal LinearResampler? Resampler { get; }

    /// <summary>Convierte un frame de salida a frame del decodificador.</summary>
    public long OutputToSourceFrame(long outputFrame) =>
        Resampler is null ? outputFrame : (long)(outputFrame * (double)Decoder.SampleRate / SampleRate);

    public int SourceChannels { get; }

    public SourceState State => (SourceState)Volatile.Read(ref _state);

    /// <summary>El decodificador llegó al final (lo que quede en el ring es lo último).</summary>
    public bool EndOfStream => Volatile.Read(ref _endOfStream) != 0;

    /// <summary>Fin real: decodificación terminada y ring vacío.</summary>
    public bool IsDrained => EndOfStream && Ring.IsEmpty;

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public ErrorCode Error { get; private set; }

    /// <summary>Frames estéreo disponibles para el consumidor.</summary>
    public int FramesAvailable => Ring.AvailableToRead / 2;

    /// <summary>Consumidor: solicita búsqueda (deja de leer hasta volver a Ready).</summary>
    public void RequestSeek(long frame)
    {
        Volatile.Write(ref _seekTarget, Math.Max(0, frame));
        Volatile.Write(ref _state, (int)SourceState.SeekRequested);
    }

    /// <summary>Worker: ejecuta una búsqueda pendiente.</summary>
    internal void ExecutePendingSeek()
    {
        long target = Volatile.Read(ref _seekTarget);
        Ring.Clear();
        Resampler?.Reset();
        Result r = Decoder.SeekToFrame(OutputToSourceFrame(target));
        Volatile.Write(ref _endOfStream, 0);
        if (r.IsFailure)
        {
            Fail(r.Error);
            return;
        }

        Volatile.Write(ref _state, (int)SourceState.Ready);
    }

    internal void MarkEndOfStream() => Volatile.Write(ref _endOfStream, 1);

    internal void Fail(ErrorCode error)
    {
        Error = error;
        Volatile.Write(ref _endOfStream, 1);
        Volatile.Write(ref _state, (int)SourceState.Failed);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Decoder.Dispose();
        }
    }
}
