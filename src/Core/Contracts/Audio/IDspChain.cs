using System;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Audio;

/// <summary>Ecualizador gráfico de 10 bandas (implementado sobre <c>AudioEffectEQ10</c>).</summary>
public interface IEqualizer
{
    bool Enabled { get; set; }

    int BandCount { get; }

    float GetBandGainDb(int band);

    void SetBandGainDb(int band, float gainDb);

    float PreampDb { get; set; }

    void ApplyPreset(in EqualizerPreset preset);

    EqualizerPreset CapturePreset();
}

/// <summary>
/// Velocidad de reproducción de la salida. Solo hilo principal (toca nodos de audio).
/// </summary>
public interface IPlaybackSpeedControl
{
    /// <summary>Aplica la velocidad (1 = normal) y, si se pide, compensa el tono.</summary>
    void ApplySpeed(float speed, bool preservePitch);
}

/// <summary>
/// Proveedor de espectro FFT (sobre <c>AudioEffectSpectrumAnalyzerInstance</c>).
/// <see cref="ReadMagnitudes"/> se invoca cada frame del visualizador: Zero-GC obligatorio.
/// </summary>
public interface ISpectrumProvider
{
    /// <summary>Número de bandas logarítmicas producidas.</summary>
    int BandCount { get; }

    /// <summary>Rellena magnitudes normalizadas [0,1] con suavizado temporal.</summary>
    /// <returns>Bandas escritas.</returns>
    int ReadMagnitudes(Span<float> destination, float deltaSeconds);
}
