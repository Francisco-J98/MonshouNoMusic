using System;
using System.IO;
using System.Threading;
using Godot;
using MonshouNoMusic.Audio.Decoding;
using MonshouNoMusic.Audio.Output;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Utils.Numerics;
using MonshouNoMusic.Utils.Time;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.Audio.Engine;

/// <summary>
/// Motor de reproducción con hilo de bombeo propio ("MonshouNoMusic.AudioPump").
/// <para><b>Por qué un hilo propio:</b> en Android, al pasar a segundo plano Godot pausa el bucle
/// principal (no hay <c>_Process</c>). El motor no depende de él: usa solo APIs de audio seguras
/// entre hilos (<see cref="AudioStreamPlaybackPolyphonic"/> para MP3/Ogg/WAV y
/// <see cref="AudioStreamGeneratorPlayback"/> para FLAC), así que avanza de pista, hace gapless y
/// crossfade igual con la pantalla apagada.</para>
/// <para><b>Gapless:</b> FLAC→FLAC a la misma frecuencia es exacto a nivel de muestra (se concatena
/// PCM en el mismo generador). Entre voces nativas el arranque se programa con espera activa en los
/// últimos milisegundos; la precisión queda limitada al bloque de mezcla del driver (~5–20 ms).</para>
/// <para>Zero-GC en el bucle: los comandos son structs en una cola preasignada; solo la carga de
/// una pista nueva (hilo del pool) asigna.</para>
/// </summary>
public sealed class AudioEngine : IAudioEngine
{
    private const double PauseFadeSeconds = 0.04;
    private const double ResumeFadeSeconds = 0.06;
    private const double SeekFadeSeconds = 0.015;

    /// <summary>Salto manual (siguiente/anterior/elegir pista): la pista que sonaba se funde en este tiempo.</summary>
    private const double SkipFadeOutSeconds = 0.35;

    /// <summary>Entrada de la nueva pista tras un salto manual (evita el golpe del primer transitorio).</summary>
    private const double SkipFadeInSeconds = 0.08;
    private const double NativeGaplessLeadSeconds = 0.004;
    private const double NextRequestLeadSeconds = 30.0;
    private const int MinStartFrames = 2048;

    /// <summary>Espera del hilo de bombeo cuando no suena nada (los comandos lo despiertan antes).</summary>
    private const int IdleWaitMilliseconds = 250;

    /// <summary>
    /// Adelanto máximo encolado en los generadores (s). <c>AudioStreamGeneratorPlayback.ClearBuffer</c>
    /// no puede usarse mientras el generador suena, así que tras un seek/stop solo queda este
    /// remanente (que además termina con un fundido corto, ver <see cref="PushFadeOutTail"/>).
    /// </summary>
    private const double ManagedTargetLeadSeconds = 0.1;

    /// <summary>Sin mezclas durante este tiempo, el driver de audio se considera detenido (Android en pausa).</summary>
    private const double MixStallThresholdSeconds = 0.3;

    /// <summary>
    /// Cada cuánto se consulta <c>AudioServer.GetTimeSinceLastMix</c>. Esa llamada toma el cerrojo del driver y,
    /// en OpenSL, la mezcla que coincide con ella sale en silencio: se consulta pocas veces por segundo.
    /// </summary>
    private const double MixStallPollSeconds = 0.1;

    private readonly AudioOutputGraph _graph;
    private readonly DecodeWorker _decodeWorker;
    private readonly AppEventHub? _events;
    private readonly EngineCommandQueue _commands = new(128);
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly Lock _snapshotGate = new();
    private readonly Thread _pump;
    private readonly float[] _mixA = new float[16384 * 2];
    private readonly float[] _mixB = new float[16384 * 2];
    private readonly double _outputLatency;

    private volatile bool _running = true;
    private volatile IAudioEngineListener? _listener;
    private PlaybackSnapshot _snapshot = PlaybackSnapshot.Idle;

    // ---- Estado del hilo de bombeo ----
    private Voice? _current;
    private Voice? _next;
    private Voice? _outgoing;
    private PlaybackState _state = PlaybackState.Stopped;
    private AudioSettings _settings = new();
    private int _playRequestId;
    private int _nextRequestId;
    private bool _pausing;
    private float _volume = 1f;
    private float _ducking = 1f;

    // Velocidad de reproducción (1 = normal). Los reproductores de Godot la aplican con PitchScale; aquí solo
    // se usa para convertir segundos de reloj en segundos de pista.
    private float _speed = 1f;
    private volatile bool _muted;
    private float _appliedBusVolume = -1f;
    private bool _appliedMute;

    // ---- Carga de la pista pedida (1.0.7): una sola carga en curso; las pulsaciones intermedias se descartan ----
    private bool _playLoadBusy;
    private Track? _pendingPlayTrack;
    private double _pendingPlayStart;
    private int _pendingPlayRequest;

    // ---- Reloj de audio (1.0.7) ----
    private double _audioClock;
    private double _clockWall = -1;
    private double _nextStallPoll;
    private bool _mixStalled;
    private long _stallCount;

    public AudioEngine(AudioOutputGraph graph, DecodeWorker decodeWorker, AppEventHub? events)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _decodeWorker = decodeWorker ?? throw new ArgumentNullException(nameof(decodeWorker));
        _events = events;
        _outputLatency = AudioServer.GetOutputLatency();
        _pump = new Thread(PumpLoop)
        {
            IsBackground = true,
            Name = "MonshouNoMusic.AudioPump",
            Priority = ThreadPriority.Highest,
        };
        _pump.Start();
    }

    public PlaybackState State
    {
        get
        {
            lock (_snapshotGate)
            {
                return _snapshot.State;
            }
        }
    }

    public PlaybackSnapshot Snapshot
    {
        get
        {
            lock (_snapshotGate)
            {
                return _snapshot;
            }
        }
    }

    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Enqueue(new EngineCommand { Kind = EngineCommandKind.SetVolume, Value = Math.Clamp(value, 0f, 1f) });
    }

    public bool IsMuted
    {
        get => _muted;
        set => Enqueue(new EngineCommand { Kind = EngineCommandKind.SetMute, Flag = value });
    }

    public void SetListener(IAudioEngineListener? listener) => _listener = listener;

    public Result Play(Track track, double startSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(track);
        return Enqueue(new EngineCommand { Kind = EngineCommandKind.Play, Track = track, Seconds = Math.Max(0, startSeconds) });
    }

    public Result PrepareNext(Track? next) => Enqueue(new EngineCommand { Kind = EngineCommandKind.PrepareNext, Track = next });

    public void Pause() => Enqueue(new EngineCommand { Kind = EngineCommandKind.Pause });

    public void Resume() => Enqueue(new EngineCommand { Kind = EngineCommandKind.Resume });

    public void Stop() => Enqueue(new EngineCommand { Kind = EngineCommandKind.Stop });

    public Result Seek(double seconds) => Enqueue(new EngineCommand { Kind = EngineCommandKind.Seek, Seconds = Math.Max(0, seconds) });

    public void ApplySettings(AudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Enqueue(new EngineCommand { Kind = EngineCommandKind.ApplySettings, Settings = settings });
    }

    public void SetDuckingFactor(float factor) => Enqueue(new EngineCommand { Kind = EngineCommandKind.SetDucking, Value = Math.Clamp(factor, 0f, 1f) });

    /// <summary>El motor no necesita el hilo principal; se mantiene por contrato (sin trabajo).</summary>
    public void Tick(double deltaSeconds)
    {
        // Intencionadamente vacío: el bombeo corre en su propio hilo (también en segundo plano,
        // cuando _Process no se ejecuta). Se conserva por el contrato de Fase 1.
    }

    public void Dispose()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        _wake.Set();
        bool joined = _pump.Join(1000);
        if (joined)
        {
            // El hilo de bombeo ya terminó: se liberan las voces aquí (streams nativos incluidos).
            ReleaseVoice(_outgoing);
            ReleaseVoice(_current);
            ReleaseVoice(_next);
            _outgoing = null;
            _current = null;
            _next = null;
            _wake.Dispose();
        }

        // Si el hilo no terminó a tiempo (E/S colgada) el evento no se libera: liberarlo hacía que el hilo
        // lanzara ObjectDisposedException fuera de su try y cerrara el proceso con un error al salir.
    }

    private Result Enqueue(in EngineCommand command)
    {
        if (!_commands.TryEnqueue(in command))
        {
            Logger.Warning(LogCategory.Audio, "Cola de comandos de audio llena; comando descartado.");
            return Result.Fail(ErrorCode.InvalidState, "Cola de audio llena.");
        }

        _wake.Set();
        return Result.Ok;
    }

    // =====================================================================================
    // Hilo de bombeo
    // =====================================================================================

    private void PumpLoop()
    {
        while (_running)
        {
            int waitMs = 10;
            try
            {
                double now = MonotonicClock.ToSeconds(MonotonicClock.Now());
                AdvanceAudioClock(now);
                ProcessCommands(now);
                if (_state == PlaybackState.Playing || _pausing || (_state == PlaybackState.Loading && _outgoing is not null))
                {
                    waitMs = UpdatePlayback(now);
                }
                else if (_state != PlaybackState.Loading)
                {
                    // En pausa o parado no hay nada que bombear: antes el hilo despertaba 100 veces por segundo
                    // (CPU y batería en el móvil con la música parada). Cualquier comando lo despierta al momento.
                    waitMs = IdleWaitMilliseconds;
                }

                ApplyBusVolume();
                PublishSnapshot(now);
            }
            catch (Exception ex)
            {
                Logger.Exception(LogCategory.Audio, ex, "AudioPump");
                HardStop(ErrorCode.Unknown);
            }

            if (waitMs <= 0)
            {
                Thread.Yield();
                continue;
            }

            _wake.Wait(waitMs);
            _wake.Reset();
        }

        HardStop(ErrorCode.None);
    }

    private void ProcessCommands(double now)
    {
        while (_commands.TryDequeue(out EngineCommand cmd))
        {
            switch (cmd.Kind)
            {
                case EngineCommandKind.Play:
                    BeginLoad(cmd.Track!, cmd.Seconds, isNext: false);
                    break;
                case EngineCommandKind.PrepareNext:
                    DiscardNext();
                    if (cmd.Track is not null)
                    {
                        BeginLoad(cmd.Track, 0, isNext: true);
                    }

                    break;
                case EngineCommandKind.Pause:
                    BeginPause(now);
                    break;
                case EngineCommandKind.Resume:
                    DoResume(now);
                    break;
                case EngineCommandKind.Stop:
                    HardStop(ErrorCode.None);
                    break;
                case EngineCommandKind.Seek:
                    DoSeek(cmd.Seconds, now);
                    break;
                case EngineCommandKind.ApplySettings:
                    _settings = cmd.Settings!;
                    ApplySpeed(AudioSettings.ClampSpeed(_settings.PlaybackSpeed));
                    Volatile.Write(ref _volume, Math.Clamp(_settings.VolumeLinear, 0f, 1f));
                    RecomputeReplayGain(_current);
                    RecomputeReplayGain(_next);
                    break;
                case EngineCommandKind.SetDucking:
                    _ducking = cmd.Value;
                    break;
                case EngineCommandKind.SetVolume:
                    Volatile.Write(ref _volume, cmd.Value);
                    break;
                case EngineCommandKind.SetMute:
                    _muted = cmd.Flag;
                    break;
                case EngineCommandKind.VoiceLoaded:
                    OnVoiceLoaded(cmd.Voice!, cmd.RequestId, cmd.Flag, cmd.Seconds, now);
                    break;
                case EngineCommandKind.VoiceFailed:
                    OnVoiceFailed(cmd.Track!, cmd.Error, cmd.RequestId, cmd.Flag);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- Carga de voces

    private void BeginLoad(Track track, double startSeconds, bool isNext)
    {
        int requestId;
        if (isNext)
        {
            requestId = ++_nextRequestId;
        }
        else
        {
            requestId = ++_playRequestId;
            _nextRequestId++; // invalida cargas de "siguiente" en curso
            if (_state == PlaybackState.Playing && !_pausing && _current is { } playing)
            {
                // Salto suave: la pista actual se desvanece mientras se decodifica la nueva, en vez de
                // cortarse en seco (clic) y dejar un silencio durante la carga.
                double now = MonotonicClock.ToSeconds(MonotonicClock.Now());
                ReleaseVoice(_outgoing);
                DiscardNext();
                playing.BeginFade(0f, now, SkipFadeOutSeconds, FadeCurve.EqualPowerOut, stopWhenFaded: true);
                _outgoing = playing;
                _current = null;
            }
            else
            {
                StopAllVoices();
            }

            SetState(PlaybackState.Loading, ErrorCode.None);

            if (_playLoadBusy)
            {
                // Ya hay una pista cargándose: solo importa la última pulsación. Antes cada «Siguiente» lanzaba
                // su propia carga (fichero entero en memoria) y una ráfaga de pulsaciones agotaba la RAM del móvil.
                _pendingPlayTrack = track;
                _pendingPlayStart = startSeconds;
                _pendingPlayRequest = requestId;
                return;
            }

            _playLoadBusy = true;
        }

        StartLoadJob(track, startSeconds, isNext, requestId);
    }

    private void StartLoadJob(Track track, double startSeconds, bool isNext, int requestId)
    {
        var job = new LoadJob(this, track, startSeconds, isNext, requestId, _settings);
        ThreadPool.UnsafeQueueUserWorkItem(static j => j.Run(), job, preferLocal: false);
    }

    /// <summary>Terminó la carga de la pista pedida: lanza la última que se pidió mientras tanto.</summary>
    private void OnPlayLoadCompleted()
    {
        _playLoadBusy = false;
        Track? pending = _pendingPlayTrack;
        if (pending is null)
        {
            return;
        }

        _pendingPlayTrack = null;
        if (_pendingPlayRequest != _playRequestId)
        {
            return; // superada por una pausa o una parada
        }

        _playLoadBusy = true;
        StartLoadJob(pending, _pendingPlayStart, isNext: false, _pendingPlayRequest);
    }

    private void DropPendingPlay() => _pendingPlayTrack = null;

    private sealed class LoadJob(AudioEngine engine, Track track, double startSeconds, bool isNext, int requestId, AudioSettings settings)
    {
        public void Run()
        {
            Result<Voice> result;
            try
            {
                result = engine.CreateVoice(track, startSeconds, settings);
            }
            catch (Exception ex)
            {
                // Un hilo del pool con una excepción sin capturar cierra el proceso entero.
                Logger.Exception(LogCategory.Audio, ex, "Carga de pista");
                result = Result<Voice>.Fail(ErrorCode.DecoderFailure, ex.Message);
            }

            if (result.IsSuccess)
            {
                engine.Enqueue(new EngineCommand { Kind = EngineCommandKind.VoiceLoaded, Voice = result.Value, RequestId = requestId, Flag = isNext, Seconds = startSeconds });
            }
            else
            {
                engine.Enqueue(new EngineCommand { Kind = EngineCommandKind.VoiceFailed, Track = track, Error = result.Error, RequestId = requestId, Flag = isNext });
            }
        }
    }

    /// <summary>Hilo del pool: abre el fichero y construye la voz (nativa o gestionada).</summary>
    private Result<Voice> CreateVoice(Track track, double startSeconds, AudioSettings settings)
    {
        string path = track.Location.FilePath;
        AudioFormat format = track.Audio.Format;
        if (format == AudioFormat.Unknown)
        {
            format = Utils.IO.AudioFormatSniffer.DetectFile(path);
        }

        float gain = ComputeReplayGain(track, settings);
        switch (format)
        {
            case AudioFormat.Mp3:
            case AudioFormat.OggVorbis:
            case AudioFormat.Wav:
            {
                Result<AudioStream> stream = NativeStreamFactory.Load(path, format);
                if (stream.IsFailure)
                {
                    return Result<Voice>.Fail(stream.Error, stream.Detail);
                }

                return Result<Voice>.Ok(new Voice(track, stream.Value!, stream.Value!.GetLength(), gain));
            }

            case AudioFormat.Flac:
            {
                var decoder = new Decoding.Flac.FlacDecoder();
                FileStream fs;
                try
                {
                    fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
                }
                catch (Exception ex) when (Utils.IO.AtomicFile.IsIoException(ex))
                {
                    return Result<Voice>.Fail(Utils.IO.AtomicFile.MapException(ex), ex.Message);
                }

                Result open = decoder.Open(fs, leaveOpen: false);
                if (open.IsFailure)
                {
                    decoder.Dispose();
                    return Result<Voice>.Fail(open.Error, open.Detail);
                }

                ManagedOutputChannel? channel = _graph.GetChannel(decoder.SampleRate) ?? _graph.GetChannel(AudioOutputGraph.FallbackRate);
                if (channel is null)
                {
                    decoder.Dispose();
                    return Result<Voice>.Fail(ErrorCode.AudioDeviceUnavailable, "Sin canal de salida gestionado.");
                }

                var source = new ManagedSource(decoder, settings.StreamingBufferSeconds, channel.SampleRate);
                double duration = decoder.TotalFrames > 0 ? (double)decoder.TotalFrames / decoder.SampleRate : track.Audio.Duration.TotalSeconds;
                var voice = new Voice(track, source, channel, duration, gain);
                if (startSeconds > 0)
                {
                    long frame = AudioMath.SecondsToFrames(startSeconds, source.SampleRate);
                    source.RequestSeek(frame);
                    voice.StartFrame = frame;
                }

                if (!_decodeWorker.Add(source))
                {
                    voice.Dispose();
                    return Result<Voice>.Fail(ErrorCode.InvalidState, "Demasiadas fuentes activas.");
                }

                return Result<Voice>.Ok(voice);
            }

            default:
                return Result<Voice>.Fail(ErrorCode.UnsupportedFormat, path);
        }
    }

    private void OnVoiceLoaded(Voice voice, int requestId, bool isNext, double startSeconds, double now)
    {
        if (isNext)
        {
            if (requestId != _nextRequestId || _current is null)
            {
                ReleaseVoice(voice);
                return;
            }

            DiscardNext();
            _next = voice;
            return;
        }

        OnPlayLoadCompleted();
        if (requestId != _playRequestId)
        {
            ReleaseVoice(voice);
            return;
        }

        _current = voice;
        voice.AutomaticTransition = false;
        if (voice.IsNative)
        {
            voice.ClockOffset = Math.Min(startSeconds, Math.Max(0, voice.Duration - 0.05));
        }

        double fadeIn = startSeconds > 0 ? ResumeFadeSeconds : _outgoing is not null ? SkipFadeInSeconds : 0;
        StartVoice(voice, now, fadeIn, _outgoing is not null ? FadeCurve.EqualPowerIn : FadeCurve.Linear);
        SetState(PlaybackState.Playing, ErrorCode.None);
    }

    private void OnVoiceFailed(Track track, ErrorCode error, int requestId, bool isNext)
    {
        Logger.Log(LogLevel.Warning, LogCategory.Audio, $"No se pudo cargar la pista ({error}): {track.Location.FilePath}");
        if (!isNext)
        {
            OnPlayLoadCompleted();
        }

        if (isNext ? requestId != _nextRequestId : requestId != _playRequestId)
        {
            return;
        }

        if (!isNext)
        {
            SetState(PlaybackState.Error, error);
        }

        _listener?.OnTrackFailed(track, error);
    }

    // ---------------------------------------------------------------- Control

    private void StartVoice(Voice voice, double now, double fadeIn, FadeCurve curve)
    {
        voice.IsOutputting = true;
        voice.Finished = false;
        if (fadeIn > 0)
        {
            voice.FadeTo = 0f;
            voice.FadeDurationSeconds = 0;
            voice.BeginFade(1f, now, fadeIn, curve, stopWhenFaded: false);
        }
        else
        {
            voice.FadeFrom = 1f;
            voice.FadeTo = 1f;
            voice.FadeDurationSeconds = 0;
        }

        if (voice.IsNative)
        {
            float gain = voice.BaseGain * voice.FadeGainAt(now);
            float db = AudioMath.LinearToDb(gain);
            voice.PolyId = _graph.Polyphonic.PlayStream(voice.NativeStream!, (float)voice.ClockOffset, db, 1f, AudioServer.PlaybackType.Stream, AudioBusNames.Music);
            voice.LastAppliedDb = db;
            voice.ClockStart = _audioClock;
            if (voice.PolyId == Voice.InvalidPolyId)
            {
                Logger.Error(LogCategory.Audio, "El reproductor polifónico rechazó la voz (sin voces libres).");
                voice.Finished = true;
            }
        }
        else
        {
            voice.FramesSubmitted = 0;
            voice.QueuedBehindFrames = voice.Channel!.BufferedFrames;
        }
    }

    private void BeginPause(double now)
    {
        if (_state != PlaybackState.Playing || _current is null)
        {
            if (_state == PlaybackState.Loading)
            {
                _playRequestId++;
                DropPendingPlay();
                ReleaseVoice(_outgoing); // pista anterior aún en su fundido de salto
                _outgoing = null;
                SetState(PlaybackState.Stopped, ErrorCode.None);
            }

            return;
        }

        StopVoice(_outgoing);
        _outgoing = null;
        _current.BeginFade(0f, now, PauseFadeSeconds, FadeCurve.Linear, stopWhenFaded: false);
        _pausing = true;
        SetState(PlaybackState.Paused, ErrorCode.None);
    }

    private void CompletePause(double now)
    {
        _pausing = false;
        Voice? v = _current;
        if (v is null)
        {
            return;
        }

        double position = GetPosition(v);
        SuspendVoice(v, position);
        _ = now;
    }

    private void DoResume(double now)
    {
        if (_current is null || (_state != PlaybackState.Paused && !_pausing))
        {
            return;
        }

        if (_pausing)
        {
            // Reanudación durante el fundido de pausa: invertir el fundido.
            _pausing = false;
            _current.BeginFade(1f, now, ResumeFadeSeconds, FadeCurve.Linear, stopWhenFaded: false);
            SetState(PlaybackState.Playing, ErrorCode.None);
            return;
        }

        StartVoice(_current, now, ResumeFadeSeconds, FadeCurve.Linear);
        SetState(PlaybackState.Playing, ErrorCode.None);
    }

    private void DoSeek(double seconds, double now)
    {
        Voice? v = _current;
        if (v is null)
        {
            return;
        }

        seconds = Math.Clamp(seconds, 0, Math.Max(0, v.Duration - 0.05));
        StopVoice(_outgoing);
        _outgoing = null;
        bool wasOutputting = v.IsOutputting && _state == PlaybackState.Playing && !_pausing;
        PushFadeOutTail(v, now);
        SuspendVoice(v, seconds);
        v.Finished = false;
        v.NextRequested = false;
        if (wasOutputting)
        {
            StartVoice(v, now, SeekFadeSeconds, FadeCurve.Linear);
        }
    }

    /// <summary>Detiene la salida de una voz conservando la posición para reanudar.</summary>
    private void SuspendVoice(Voice v, double positionSeconds)
    {
        if (v.IsNative)
        {
            if (v.PolyId != Voice.InvalidPolyId)
            {
                _graph.Polyphonic.StopStream(v.PolyId);
                v.PolyId = Voice.InvalidPolyId;
            }

            v.ClockOffset = positionSeconds;
        }
        else
        {
            long frame = AudioMath.SecondsToFrames(positionSeconds, v.Source!.SampleRate);
            v.Source.RequestSeek(frame);
            _decodeWorker.Signal();
            v.StartFrame = frame;
            v.FramesSubmitted = 0;
            v.QueuedBehindFrames = 0;
        }

        v.IsOutputting = false;
    }

    private void StopVoice(Voice? v)
    {
        if (v is null)
        {
            return;
        }

        if (v.IsNative && v.PolyId != Voice.InvalidPolyId)
        {
            _graph.Polyphonic.StopStream(v.PolyId);
            v.PolyId = Voice.InvalidPolyId;
        }
        else if (!v.IsNative && v.IsOutputting)
        {
            PushFadeOutTail(v, MonotonicClock.ToSeconds(MonotonicClock.Now()));
        }

        v.IsOutputting = false;
    }

    /// <summary>
    /// Cierra una voz gestionada sin clic: añade tras lo ya encolado un fundido a silencio de
    /// <see cref="SeekFadeSeconds"/> leído de la propia fuente.
    /// </summary>
    private void PushFadeOutTail(Voice v, double now)
    {
        if (v.IsNative || !v.IsOutputting || v.Source is not { State: ManagedSource.SourceState.Ready } source)
        {
            return;
        }

        float g0 = v.BaseGain * v.FadeGainAt(now);
        if (g0 <= 1e-4f)
        {
            return;
        }

        ManagedOutputChannel channel = v.Channel!;
        int frames = Math.Min((int)(SeekFadeSeconds * source.SampleRate), Math.Min(channel.FreeFrames, _mixA.Length / 2));
        if (frames <= 0)
        {
            return;
        }

        Span<float> tail = _mixA.AsSpan(0, frames * 2);
        int read = source.Ring.Read(tail) / 2;
        if (read <= 0)
        {
            return;
        }

        ApplyRamp(tail[..(read * 2)], g0, 0f);
        channel.Push(tail[..(read * 2)]);
    }

    private void ReleaseVoice(Voice? v)
    {
        if (v is null)
        {
            return;
        }

        StopVoice(v);
        if (v.Source is not null)
        {
            _decodeWorker.Remove(v.Source);
        }

        v.Dispose();
    }

    private void DiscardNext()
    {
        ReleaseVoice(_next);
        _next = null;
    }

    private void StopAllVoices()
    {
        ReleaseVoice(_outgoing);
        ReleaseVoice(_current);
        ReleaseVoice(_next);
        _outgoing = null;
        _current = null;
        _next = null;
        _pausing = false;
    }

    private void HardStop(ErrorCode error)
    {
        _playRequestId++;
        DropPendingPlay();
        _nextRequestId++;
        StopAllVoices();
        SetState(error == ErrorCode.None ? PlaybackState.Stopped : PlaybackState.Error, error);
    }

    // ---------------------------------------------------------------- Bucle de reproducción

    /// <returns>Milisegundos a esperar hasta la siguiente iteración (0 = ceder y repetir).</returns>
    private int UpdatePlayback(double now)
    {
        Voice? cur = _current;
        if (cur is null)
        {
            // Cargando tras un salto manual: la pista anterior termina su fundido de salida.
            if (_outgoing is { } fading)
            {
                UpdateNativeGain(fading, now);
                FeedManagedVoices(now);
                if (fading.Finished || fading.IsFadeComplete(now)
                    || (fading.IsNative && fading.PolyId != Voice.InvalidPolyId && !_graph.Polyphonic.IsStreamPlaying(fading.PolyId)))
                {
                    ReleaseVoice(fading);
                    _outgoing = null;
                }

                return 5;
            }

            return 10;
        }

        // Fundido de pausa terminado.
        if (_pausing && cur.IsFadeComplete(now))
        {
            CompletePause(now);
            return 10;
        }

        UpdateNativeGain(cur, now);
        UpdateNativeGain(_outgoing, now);
        FeedManagedVoices(now);
        if (_current is not { } audible)
        {
            return 10;
        }

        // FeedChannel pudo enlazar ya la pista siguiente en el mismo bloque. Sin esto se tomaba el fin de la anterior por
        // el de la nueva: se descartaba, la cola «acababa» y volvía a empezar tras un silencio de unos 75 ms.
        cur = audible;

        if (_outgoing is { IsNative: true } og && og.PolyId != Voice.InvalidPolyId && !_graph.Polyphonic.IsStreamPlaying(og.PolyId))
        {
            og.Finished = true;
        }

        if (_outgoing is not null && (_outgoing.Finished || (_outgoing.StopWhenFaded && _outgoing.IsFadeComplete(now))))
        {
            ReleaseVoice(_outgoing);
            _outgoing = null;
        }

        if (_pausing)
        {
            return 5;
        }

        AnnounceIfAudible(cur);
        double position = GetPosition(cur);

        // Tiempo real que queda (a 2× una pista se acaba en la mitad): fundidos y enlaces van en tiempo real.
        double remaining = (cur.Duration - position) / _speed;

        if (!cur.NextRequested && (remaining <= NextRequestLeadSeconds || cur.Duration <= NextRequestLeadSeconds) && cur.AnnouncedAudible)
        {
            cur.NextRequested = true;
            _listener?.OnNextTrackRequested(cur.Track);
        }

        // Crossfade.
        float crossfade = _settings.CrossfadeSeconds;
        Voice? next = _next;
        if (next is not null && crossfade > 0.05f && remaining <= crossfade && cur.Duration > crossfade * 2 && _outgoing is null)
        {
            BeginTransition(cur, next, now, crossfade);
            return 5;
        }

        // Gapless nativo: espera activa en los últimos milisegundos.
        if (cur.IsNative)
        {
            bool ended = cur.PolyId == Voice.InvalidPolyId || !_graph.Polyphonic.IsStreamPlaying(cur.PolyId) || remaining <= 0;
            if (next is not null && _settings.GaplessEnabled && remaining <= NativeGaplessLeadSeconds)
            {
                BeginTransition(cur, next, now, 0);
                return 5;
            }

            if (ended)
            {
                cur.Finished = true;
                OnCurrentFinished(now);
                return 5;
            }

            if (next is not null && _settings.GaplessEnabled && remaining < 0.03)
            {
                return 0; // espera activa
            }

            return remaining < 0.2 ? 2 : 10;
        }

        // Gestionada: el fin se detecta al drenar la fuente (la transición gapless ocurre en FeedChannel).
        if (cur.Finished)
        {
            OnCurrentFinished(now);
        }

        return 5;
    }

    private void BeginTransition(Voice cur, Voice next, double now, float crossfadeSeconds)
    {
        _next = null;
        next.AutomaticTransition = true;
        if (crossfadeSeconds > 0)
        {
            cur.BeginFade(0f, now, crossfadeSeconds, FadeCurve.EqualPowerOut, stopWhenFaded: true);
            _outgoing = cur;
            _current = next;
            StartVoice(next, now, crossfadeSeconds, FadeCurve.EqualPowerIn);
        }
        else
        {
            // Gapless: la voz saliente sigue hasta su fin natural.
            cur.StopWhenFaded = false;
            _outgoing = cur;
            _current = next;
            StartVoice(next, now, 0, FadeCurve.Linear);
        }
    }

    private void OnCurrentFinished(double now)
    {
        Voice finished = _current!;
        Voice? next = _next;
        if (next is not null)
        {
            _next = null;
            ReleaseVoice(_outgoing);
            _outgoing = finished;
            _current = next;
            next.AutomaticTransition = true;
            StartVoice(next, now, 0, FadeCurve.Linear);
            return;
        }

        Track last = finished.Track;
        ReleaseVoice(finished);
        _current = null;
        SetState(PlaybackState.Stopped, ErrorCode.None);
        _listener?.OnQueueEnded(last);
    }

    private void AnnounceIfAudible(Voice v)
    {
        if (v.AnnouncedAudible)
        {
            return;
        }

        // Nativa: audible al arrancar. Gestionada: cuando el generador ya consumió los frames de la
        // voz anterior que tenía delante (transición gapless en el mismo canal).
        bool audible = v.IsNative || (v.FramesSubmitted > 0 && ConsumedSinceStart(v) >= 0);

        if (!audible)
        {
            return;
        }

        v.AnnouncedAudible = true;
        _listener?.OnTrackStarted(v.Track, v.AutomaticTransition);
        _events?.DeferredTrackChanged.Enqueue(new TrackChangedEvent(TrackId.None, v.Track.Id, -1, v.AutomaticTransition));
    }

    /// <summary>Frames de la voz gestionada ya reproducidos (negativo: aún suena la voz anterior).</summary>
    private static long ConsumedSinceStart(Voice v)
    {
        long buffered = v.Channel!.BufferedFrames;
        return v.FramesSubmitted - buffered;
    }

    private double GetPosition(Voice v)
    {
        if (v.IsNative)
        {
            if (v.PolyId == Voice.InvalidPolyId)
            {
                return v.ClockOffset;
            }

            return v.ClockOffset + (Math.Max(0, _audioClock - v.ClockStart) * _speed);
        }

        long consumed = Math.Max(0, ConsumedSinceStart(v));
        return (double)(v.StartFrame + consumed) / v.Source!.SampleRate;
    }

    /// <summary>
    /// Cambia la velocidad. Las voces nativas calculan su posición como «origen + reloj × velocidad»: antes de
    /// cambiarla se fija como nuevo origen la posición actual, para que la barra no salte. Las gestionadas
    /// cuentan frames consumidos y no necesitan nada.
    /// </summary>
    private void ApplySpeed(float speed)
    {
        if (speed == _speed)
        {
            return;
        }

        RebaseNativeClock(_current);
        RebaseNativeClock(_outgoing);
        _speed = speed;
    }

    private void RebaseNativeClock(Voice? v)
    {
        if (v is null || !v.IsNative || v.PolyId == Voice.InvalidPolyId)
        {
            return;
        }

        v.ClockOffset = GetPosition(v);
        v.ClockStart = _audioClock;
    }

    private void UpdateNativeGain(Voice? v, double now)
    {
        if (v is null || !v.IsNative || v.PolyId == Voice.InvalidPolyId)
        {
            return;
        }

        float gain = v.BaseGain * v.FadeGainAt(now);
        float db = AudioMath.LinearToDb(gain);
        if (MathF.Abs(db - v.LastAppliedDb) > 0.05f || float.IsNaN(v.LastAppliedDb))
        {
            _graph.Polyphonic.SetStreamVolume(v.PolyId, db);
            v.LastAppliedDb = db;
        }
    }

    // ---------------------------------------------------------------- Voces gestionadas

    private void FeedManagedVoices(double now)
    {
        Voice? a = _current is { IsNative: false, IsOutputting: true } ? _current : null;
        Voice? b = _outgoing is { IsNative: false, IsOutputting: true } ? _outgoing : null;
        if (a is null && b is null)
        {
            return;
        }

        if (a is not null && b is not null && ReferenceEquals(a.Channel, b.Channel))
        {
            FeedChannel(a.Channel!, b, a, now);
            return;
        }

        if (b is not null)
        {
            FeedChannel(b.Channel!, b, null, now);
        }

        if (a is not null)
        {
            FeedChannel(a.Channel!, a, null, now);
        }
    }

    /// <summary>
    /// Llena el generador de <paramref name="channel"/> con <paramref name="primary"/> (y opcionalmente
    /// mezcla <paramref name="secondary"/> en crossfade). Gapless exacto: si la primaria se agota y la
    /// siguiente preparada usa el mismo canal, continúa en el mismo bloque.
    /// </summary>
    private void FeedChannel(ManagedOutputChannel channel, Voice primary, Voice? secondary, double now)
    {
        // El margen se mide en tiempo real: a 2× el generador consume el doble de frames por segundo, así que
        // se le adelanta el doble (si no, se quedaba sin datos entre dos vueltas del bombeo y sonaba a saltos).
        int targetLead = Math.Min(channel.CapacityFrames, (int)(ManagedTargetLeadSeconds * Math.Max(1f, _speed) * channel.SampleRate));
        int room = Math.Min(channel.FreeFrames, targetLead - channel.BufferedFrames);
        int maxFrames = Math.Min(room, _mixA.Length / 2);
        if (maxFrames <= 256)
        {
            return;
        }

        Span<float> outBuf = _mixA.AsSpan(0, maxFrames * 2);
        int produced = ReadVoice(primary, outBuf, now, out bool primaryDrained);

        if (secondary is not null)
        {
            Span<float> tmp = _mixB.AsSpan(0, maxFrames * 2);
            int secFrames = ReadVoice(secondary, tmp, now, out _);
            if (secFrames > produced)
            {
                outBuf[(produced * 2)..(secFrames * 2)].Clear();
                produced = secFrames;
            }

            AudioMath.MixInto(outBuf[..(secFrames * 2)], tmp[..(secFrames * 2)], 1f);
        }

        // Gapless exacto en el mismo canal.
        if (primaryDrained && ReferenceEquals(primary, _current) && _next is { IsNative: false } nxt
            && ReferenceEquals(nxt.Channel, channel) && _settings.GaplessEnabled && _settings.CrossfadeSeconds <= 0.05f
            && nxt.Source!.State == ManagedSource.SourceState.Ready)
        {
            channel.Push(outBuf[..(produced * 2)]);
            primary.Finished = true;
            primary.IsOutputting = false; // el canal pasa a pertenecer a la siguiente voz: no limpiarlo
            _next = null;
            _outgoing = primary;
            _current = nxt;
            nxt.AutomaticTransition = true;
            nxt.IsOutputting = true;
            nxt.FramesSubmitted = 0;
            nxt.QueuedBehindFrames = channel.BufferedFrames;
            int nextRoom = Math.Min(Math.Min(channel.FreeFrames, targetLead - channel.BufferedFrames), _mixA.Length / 2);
            if (nextRoom > 0)
            {
                int more = ReadVoice(nxt, _mixA.AsSpan(0, nextRoom * 2), now, out _);
                channel.Push(_mixA.AsSpan(0, more * 2));
            }
            return;
        }

        if (produced > 0)
        {
            channel.Push(outBuf[..(produced * 2)]);
        }

        // Fin real cuando la fuente se agotó Y el generador ya reprodujo lo enviado.
        if (primaryDrained && channel.BufferedFrames <= 64)
        {
            primary.Finished = true;
        }
    }

    /// <summary>Lee de la fuente aplicando ReplayGain y fundido (rampa por bloque, sin clics).</summary>
    private int ReadVoice(Voice v, Span<float> destination, double now, out bool drained)
    {
        drained = false;
        ManagedSource source = v.Source!;
        if (source.State == ManagedSource.SourceState.Failed)
        {
            drained = true;
            return 0;
        }

        if (source.State != ManagedSource.SourceState.Ready)
        {
            return 0;
        }

        // Al arrancar, esperar un mínimo en el ring para no producir microcortes.
        if (v.FramesSubmitted == 0 && source.FramesAvailable < MinStartFrames && !source.EndOfStream)
        {
            _decodeWorker.Signal();
            return 0;
        }

        int samples = source.Ring.Read(destination);
        int frames = samples / 2;
        _decodeWorker.Signal();
        if (frames == 0)
        {
            drained = source.IsDrained;
            return 0;
        }

        double blockSeconds = (double)frames / source.SampleRate;
        float g0 = v.BaseGain * v.FadeGainAt(now);
        float g1 = v.BaseGain * v.FadeGainAt(now + blockSeconds);
        ApplyRamp(destination[..samples], g0, g1);
        v.FramesSubmitted += frames;
        drained = source.IsDrained;
        return frames;
    }

    private static void ApplyRamp(Span<float> stereo, float from, float to)
    {
        if (MathF.Abs(from - to) < 1e-5f)
        {
            AudioMath.ApplyGain(stereo, from);
            return;
        }

        int frames = stereo.Length / 2;
        float step = (to - from) / frames;
        float g = from;
        for (int i = 0; i < frames; i++)
        {
            stereo[2 * i] *= g;
            stereo[(2 * i) + 1] *= g;
            g += step;
        }
    }

    // ---------------------------------------------------------------- Estado

    private void SetState(PlaybackState state, ErrorCode error)
    {
        if (_state == state)
        {
            return;
        }

        PlaybackState previous = _state;
        _state = state;
        _listener?.OnStateChanged(previous, state, error);
        _events?.DeferredPlaybackState.Enqueue(new PlaybackStateChangedEvent(previous, state, error));
    }

    private void ApplyBusVolume()
    {
        float target = _muted ? 0f : Volatile.Read(ref _volume) * _ducking;
        if (MathF.Abs(target - _appliedBusVolume) > 0.0005f)
        {
            AudioServer.SetBusVolumeLinear(_graph.MusicBusIndex, target);
            _appliedBusVolume = target;
        }

        if (_muted != _appliedMute)
        {
            AudioServer.SetBusMute(_graph.MusicBusIndex, _muted);
            _appliedMute = _muted;
        }
    }

    /// <summary>
    /// Avanza el reloj de audio con el reloj de pared salvo cuando el driver deja de mezclar. Android pausa el
    /// driver de Godot al bloquear la pantalla o salir de la app (<c>GodotLib.focusout</c>) hasta que el plugin
    /// lo reactiva; durante ese hueco las voces nativas no avanzan, así que su posición tampoco debe hacerlo.
    /// Sin asignaciones.
    /// </summary>
    private void AdvanceAudioClock(double now)
    {
        if (_clockWall < 0)
        {
            _clockWall = now;
            return;
        }

        double dt = now - _clockWall;
        _clockWall = now;
        if (dt <= 0)
        {
            return;
        }

        if (now >= _nextStallPoll)
        {
            _nextStallPoll = now + MixStallPollSeconds;
            double sinceMix = AudioServer.GetTimeSinceLastMix();
            if (double.IsFinite(sinceMix) && sinceMix > MixStallThresholdSeconds && sinceMix < 86400)
            {
                if (!_mixStalled)
                {
                    // Lo contado desde la última mezcla real no ha sonado: se descuenta.
                    _mixStalled = true;
                    _stallCount++;
                    _audioClock = Math.Max(0, _audioClock + dt - sinceMix);
                }

                return;
            }

            if (_mixStalled)
            {
                // El driver volvió a mezclar hace sinceMix segundos.
                _mixStalled = false;
                _audioClock += Math.Clamp(sinceMix, 0, dt);
                return;
            }
        }

        if (!_mixStalled)
        {
            _audioClock += dt;
        }
    }

    /// <summary>Veces que se detectó el driver de audio detenido (diagnóstico).</summary>
    public long AudioStallCount => Interlocked.Read(ref _stallCount);

    private void PublishSnapshot(double now)
    {
        _ = now;
        Voice? v = _current;
        double position = 0;
        double duration = 0;
        TrackId id = TrackId.None;
        if (v is not null)
        {
            position = GetPosition(v);
            if (v.IsNative && v.PolyId != Voice.InvalidPolyId)
            {
                position -= _outputLatency; // posición audible
            }

            duration = v.Duration;
            position = Math.Clamp(position, 0, Math.Max(0, duration));
            id = v.Track.Id;
        }

        var snapshot = new PlaybackSnapshot(_state, id, position, duration, Volatile.Read(ref _volume), RepeatMode.Off, ShuffleMode.Off, -1, 0);
        lock (_snapshotGate)
        {
            _snapshot = snapshot;
        }
    }

    private void RecomputeReplayGain(Voice? v)
    {
        if (v is not null)
        {
            v.BaseGain = ComputeReplayGain(v.Track, _settings);
            v.LastAppliedDb = float.NaN;
        }
    }

    private static float ComputeReplayGain(Track track, AudioSettings settings)
    {
        ReplayGainInfo rg = track.ReplayGain;
        return settings.ReplayGainMode switch
        {
            ReplayGainMode.Off => 1f,
            ReplayGainMode.Track => AudioMath.ReplayGainLinear(rg.TrackGainDb, rg.TrackPeak, settings.ReplayGainPreampDb, settings.ReplayGainPreventClipping),
            ReplayGainMode.Album or ReplayGainMode.Smart when rg.HasAlbumGain => AudioMath.ReplayGainLinear(rg.AlbumGainDb, rg.AlbumPeak, settings.ReplayGainPreampDb, settings.ReplayGainPreventClipping),
            _ => AudioMath.ReplayGainLinear(rg.TrackGainDb, rg.TrackPeak, settings.ReplayGainPreampDb, settings.ReplayGainPreventClipping),
        };
    }
}
