using System;
using System.Threading;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Audio.Decoding;

/// <summary>
/// Hilo de decodificación dedicado: mantiene llenos los <see cref="MonshouNoMusic.Core.Primitives.RingBuffer{T}"/> de las fuentes
/// gestionadas activas (máx. <see cref="MaxSources"/>: actual + siguiente/crossfade). Aísla picos de
/// E/S (tarjeta SD lenta) y de CPU del hilo de bombeo de audio. Zero-GC en el bucle.
/// </summary>
public sealed class DecodeWorker : IDisposable
{
    public const int MaxSources = 4;
    private const int ChunkFrames = 4096;
    private const int IdleWaitMilliseconds = 1000;

    private readonly ManagedSource?[] _sources = new ManagedSource?[MaxSources];
    private readonly Lock _gate = new();

    /// <summary>
    /// Se mantiene mientras se decodifica una fuente. <see cref="Remove"/> lo atraviesa antes de volver, así que
    /// quien libera la fuente después nunca lo hace con el worker dentro de ella. Antes se podía liberar a mitad de
    /// un <c>Read</c> (saltos rápidos de pista): el búfer del decodificador volvía al <c>ArrayPool</c> mientras
    /// seguía escribiéndose y otra pista recibía datos corruptos.
    /// </summary>
    private readonly Lock _serviceGate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private float[] _decodeScratch = new float[ChunkFrames * 8];
    private readonly float[] _stereoScratch = new float[ChunkFrames * 2];
    private readonly float[] _resampleScratch = new float[ChunkFrames * 2 * 16];
    private volatile bool _running = true;

    public DecodeWorker()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "MonshouNoMusic.Decode",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    /// <summary>Registra una fuente y empieza a llenarla.</summary>
    public bool Add(ManagedSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            for (int i = 0; i < _sources.Length; i++)
            {
                if (_sources[i] is null)
                {
                    _sources[i] = source;
                    _wake.Set();
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Retira una fuente (no la libera). Al volver, el worker ya no la está usando.</summary>
    public void Remove(ManagedSource source)
    {
        lock (_gate)
        {
            for (int i = 0; i < _sources.Length; i++)
            {
                if (ReferenceEquals(_sources[i], source))
                {
                    _sources[i] = null;
                }
            }
        }

        if (Thread.CurrentThread != _thread)
        {
            // Barrera: espera a que termine el bloque que se esté decodificando (como mucho un trozo de 4096 frames).
            lock (_serviceGate)
            {
            }
        }
    }

    /// <summary>Despierta al worker (el consumidor ha liberado espacio o pide un seek).</summary>
    public void Signal() => _wake.Set();

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        if (_thread.Join(1000))
        {
            _wake.Dispose();
        }

        // Si el hilo sigue dentro de una lectura colgada no se libera el evento: al volver lo usaría ya
        // liberado y la excepción, fuera de todo try, cerraría el proceso.
    }

    private void Run()
    {
        while (_running)
        {
            bool didWork = false;
            bool anySource = false;
            for (int i = 0; i < MaxSources; i++)
            {
                lock (_serviceGate)
                {
                    ManagedSource? source;
                    lock (_gate)
                    {
                        source = _sources[i];
                    }

                    if (source is null || source.IsDisposed)
                    {
                        continue;
                    }

                    anySource = true;

                    try
                    {
                        didWork |= Service(source);
                    }
                    catch (Exception ex)
                    {
                        // Un fichero que falla (SD extraída, E/S) nunca tumba el hilo.
                        Logger.Exception(LogCategory.Decoder, ex, "DecodeWorker");
                        source.Fail(ErrorCode.DecoderFailure);
                    }
                }
            }

            if (!didWork)
            {
                // Sin fuentes (no suena FLAC) el hilo duerme hasta que Add lo despierte; antes sondeaba 66 veces
                // por segundo durante toda la vida de la app.
                _wake.WaitOne(anySource ? 15 : IdleWaitMilliseconds);
            }
        }
    }

    private bool Service(ManagedSource source)
    {
        if (source.State == ManagedSource.SourceState.SeekRequested)
        {
            source.ExecutePendingSeek();
            return true;
        }

        if (source.State != ManagedSource.SourceState.Ready || source.EndOfStream)
        {
            return false;
        }

        int freeFrames = source.Ring.AvailableToWrite / 2;
        int worstCaseOut = source.Resampler is null ? ChunkFrames : source.Resampler.MaxOutputFrames(ChunkFrames);
        if (freeFrames < worstCaseOut)
        {
            return false;
        }

        int channels = source.SourceChannels;
        int needed = ChunkFrames * channels;
        if (_decodeScratch.Length < needed)
        {
            _decodeScratch = new float[needed]; // solo ocurre una vez para >8 canales
        }

        int samples = source.Decoder.Read(_decodeScratch.AsSpan(0, needed));
        if (samples < 0)
        {
            source.Fail(source.Decoder.LastError == ErrorCode.None ? ErrorCode.DecoderFailure : source.Decoder.LastError);
            return true;
        }

        if (samples == 0)
        {
            source.MarkEndOfStream();
            return true;
        }

        int frames = StereoMapper.ToStereo(_decodeScratch.AsSpan(0, samples), channels, _stereoScratch);
        if (source.Resampler is { } resampler)
        {
            int outFrames = resampler.Process(_stereoScratch.AsSpan(0, frames * 2), _resampleScratch);
            source.Ring.Write(_resampleScratch.AsSpan(0, outFrames * 2));
        }
        else
        {
            source.Ring.Write(_stereoScratch.AsSpan(0, frames * 2));
        }
        return true;
    }
}
