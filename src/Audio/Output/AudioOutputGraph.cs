using System;
using Godot;
using MonshouNoMusic.Core.Logging;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.Audio.Output;

/// <summary>
/// Construye el grafo de salida en el hilo principal (una vez, al arrancar):
/// <code>
/// [Polyphonic player] ─┐
/// [Generator 44.1k]   ─┼─► bus "Music": Amplify(preamp) → EQ10 → HardLimiter → SpectrumAnalyzer ─► Master
/// [Generator 48k] …    ─┘
/// </code>
/// Todos los reproductores quedan sonando permanentemente: el hilo de bombeo solo usa APIs
/// thread-safe (<see cref="AudioStreamPlaybackPolyphonic"/> y <see cref="AudioStreamGeneratorPlayback"/>),
/// por lo que no necesita el bucle principal y sigue funcionando en segundo plano en Android.
/// </summary>
public sealed class AudioOutputGraph : IDisposable, Core.Contracts.Audio.IPlaybackSpeedControl
{
    /// <summary>
    /// Frecuencias con canal gestionado propio (cubren prácticamente todo el FLAC existente). Las
    /// demás se remuestrean a <see cref="FallbackRate"/> en el hilo de decodificación.
    /// </summary>
    public static ReadOnlySpan<int> ManagedRates => [44100, 48000, 88200, 96000, 176400, 192000, 32000, 22050];

    /// <summary>Frecuencia destino para fuentes sin canal propio.</summary>
    public const int FallbackRate = 48000;

    private readonly ManagedOutputChannel[] _channels;
    private const int ShutdownDrainMilliseconds = 150;
    private readonly AudioEffectPitchShift _pitch;
    private bool _disposed;
    private float _appliedSpeed = 1f;
    private bool _appliedPreserve;

    private AudioOutputGraph(int busIndex, AudioStreamPlayer polyPlayer, AudioStreamPlaybackPolyphonic poly, ManagedOutputChannel[] channels,
        AudioEffectAmplify preamp, AudioEffectEQ10 equalizer, AudioEffectSpectrumAnalyzer spectrum, AudioEffectPitchShift pitch)
    {
        _pitch = pitch;
        MusicBusIndex = busIndex;
        PolyphonicPlayer = polyPlayer;
        Polyphonic = poly;
        _channels = channels;
        Preamp = preamp;
        Equalizer = equalizer;
        Spectrum = spectrum;
    }

    public int MusicBusIndex { get; }

    public AudioStreamPlayer PolyphonicPlayer { get; }

    /// <summary>Playback polifónico para voces nativas (MP3/Ogg/WAV).</summary>
    public AudioStreamPlaybackPolyphonic Polyphonic { get; }

    public AudioEffectAmplify Preamp { get; }

    public AudioEffectEQ10 Equalizer { get; }

    public AudioEffectSpectrumAnalyzer Spectrum { get; }

    /// <summary>
    /// Velocidad de reproducción: todos los reproductores cambian su <c>PitchScale</c> (más rápido = más agudo)
    /// y, si se pide conservar el tono, un <see cref="AudioEffectPitchShift"/> al final del bus lo devuelve a
    /// su sitio. A velocidad normal el efecto queda desactivado y no cuesta nada. Solo hilo principal.
    /// </summary>
    public void ApplySpeed(float speed, bool preservePitch)
    {
        if (_disposed)
        {
            return;
        }

        speed = Core.Domain.AudioSettings.ClampSpeed(speed);
        if (speed == _appliedSpeed && preservePitch == _appliedPreserve)
        {
            return;
        }

        _appliedSpeed = speed;
        _appliedPreserve = preservePitch;
        if (GodotObject.IsInstanceValid(PolyphonicPlayer))
        {
            PolyphonicPlayer.PitchScale = speed;
        }

        foreach (ManagedOutputChannel channel in _channels)
        {
            if (GodotObject.IsInstanceValid(channel.Player))
            {
                channel.Player.PitchScale = speed;
            }
        }

        bool correct = preservePitch && MathF.Abs(speed - 1f) > 0.001f;
        _pitch.PitchScale = correct ? 1f / speed : 1f;
        AudioServer.SetBusEffectEnabled(MusicBusIndex, AudioBusNames.PitchEffectIndex, correct);
    }

    /// <summary>Canal gestionado para una frecuencia, o null si no existe.</summary>
    public ManagedOutputChannel? GetChannel(int sampleRate)
    {
        foreach (ManagedOutputChannel c in _channels)
        {
            if (c.SampleRate == sampleRate)
            {
                return c;
            }
        }

        return null;
    }

    /// <summary>Crea buses, efectos y reproductores bajo <paramref name="host"/>. Solo hilo principal.</summary>
    public static AudioOutputGraph Create(Node host, float generatorBufferSeconds = 0.25f)
    {
        ArgumentNullException.ThrowIfNull(host);
        int bus = AudioServer.GetBusIndex(AudioBusNames.Music);
        if (bus < 0)
        {
            AudioServer.AddBus();
            bus = AudioServer.BusCount - 1;
            AudioServer.SetBusName(bus, AudioBusNames.Music);
        }

        AudioServer.SetBusSend(bus, AudioBusNames.Master);
        while (AudioServer.GetBusEffectCount(bus) > 0)
        {
            AudioServer.RemoveBusEffect(bus, 0);
        }

        var preamp = new AudioEffectAmplify { VolumeDb = 0f };
        var eq = new AudioEffectEQ10();
        var limiter = new AudioEffectHardLimiter { CeilingDb = -0.3f, PreGainDb = 0f };
        var spectrum = new AudioEffectSpectrumAnalyzer { FftSize = AudioEffectSpectrumAnalyzer.FftSizeEnum.Size2048, BufferLength = 0.1f };
        AudioServer.AddBusEffect(bus, preamp, AudioBusNames.PreampEffectIndex);
        AudioServer.AddBusEffect(bus, eq, AudioBusNames.EqualizerEffectIndex);
        AudioServer.AddBusEffect(bus, limiter, AudioBusNames.LimiterEffectIndex);
        AudioServer.AddBusEffect(bus, spectrum, AudioBusNames.SpectrumEffectIndex);
        var pitch = new AudioEffectPitchShift { PitchScale = 1f, Oversampling = 4, FftSize = AudioEffectPitchShift.FftSizeEnum.Size2048 };
        AudioServer.AddBusEffect(bus, pitch, AudioBusNames.PitchEffectIndex);
        AudioServer.SetBusEffectEnabled(bus, AudioBusNames.EqualizerEffectIndex, false);
        AudioServer.SetBusEffectEnabled(bus, AudioBusNames.PitchEffectIndex, false);

        var polyStream = new AudioStreamPolyphonic { Polyphony = 6 };
        AudioStreamPlayer polyPlayer = CreatePlayer(host, "NativeVoices", polyStream);
        var poly = (AudioStreamPlaybackPolyphonic)polyPlayer.GetStreamPlayback();

        ReadOnlySpan<int> rates = ManagedRates;
        var channels = new ManagedOutputChannel[rates.Length];
        for (int i = 0; i < rates.Length; i++)
        {
            var gen = new AudioStreamGenerator
            {
                MixRateMode = AudioStreamGenerator.AudioStreamGeneratorMixRate.Custom,
                MixRate = rates[i],
                BufferLength = generatorBufferSeconds,
            };
            AudioStreamPlayer player = CreatePlayer(host, "Managed" + rates[i].ToString(System.Globalization.CultureInfo.InvariantCulture), gen);
            var playback = (AudioStreamGeneratorPlayback)player.GetStreamPlayback();
            channels[i] = new ManagedOutputChannel(rates[i], player, playback);
        }

        Logger.Log(LogLevel.Info, LogCategory.Audio, $"Grafo de audio listo: bus Music={bus}, mezcla={AudioServer.GetMixRate()} Hz, latencia={AudioServer.GetOutputLatency() * 1000:F0} ms, canales gestionados={channels.Length}");
        return new AudioOutputGraph(bus, polyPlayer, poly, channels, preamp, eq, spectrum, pitch);
    }

    /// <summary>Detiene los reproductores y libera streams/playbacks. Solo hilo principal, tras parar el motor.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleasePlayer(PolyphonicPlayer, Polyphonic);
        foreach (ManagedOutputChannel channel in _channels)
        {
            ReleasePlayer(channel.Player, channel.Playback);
        }

        // AudioServer retira los playbacks detenidos en su hilo de mezcla: se le deja procesar unos
        // bloques para que las referencias nativas se liberen antes de cerrar (sin fugas en ObjectDB).
        System.Threading.Thread.Sleep(ShutdownDrainMilliseconds);
        Logger.Info(LogCategory.Audio, $"Grafo de audio liberado");
    }

    private static void ReleasePlayer(AudioStreamPlayer player, AudioStreamPlayback playback)
    {
        if (!GodotObject.IsInstanceValid(player))
        {
            return;
        }

        AudioStream? stream = player.Stream;
        player.Stop();
        player.Stream = null;
        playback.Dispose();
        stream?.Dispose();
    }

    private static AudioStreamPlayer CreatePlayer(Node host, string name, AudioStream stream)
    {
        var player = new AudioStreamPlayer
        {
            Name = name,
            Stream = stream,
            Bus = AudioBusNames.Music,
            ProcessMode = Node.ProcessModeEnum.Always,
        };
        host.AddChild(player);
        player.Play();
        return player;
    }
}
