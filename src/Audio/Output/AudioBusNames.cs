using Godot;

namespace MonshouNoMusic.Audio.Output;

/// <summary>Nombres de bus y efectos cacheados como <see cref="StringName"/> (sin conversiones por llamada).</summary>
public static class AudioBusNames
{
    public static readonly StringName Master = "Master";
    public static readonly StringName Music = "Music";

    /// <summary>Orden fijo de efectos en el bus Music.</summary>
    public const int PreampEffectIndex = 0;
    public const int EqualizerEffectIndex = 1;
    public const int LimiterEffectIndex = 2;
    public const int SpectrumEffectIndex = 3;

    /// <summary>Corrección de tono al cambiar la velocidad (desactivado a velocidad normal).</summary>
    public const int PitchEffectIndex = 4;
}
