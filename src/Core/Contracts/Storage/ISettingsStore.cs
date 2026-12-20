using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Core.Contracts.Storage;

/// <summary>Ajustes de la aplicación persistidos atómicamente.</summary>
public sealed record AppSettings
{
    public AudioSettings Audio { get; init; } = new();
    public ThemeMode Theme { get; init; } = ThemeMode.AmoledBlack;

    /// <summary>Color de acento RGBA8888.</summary>
    public uint AccentRgba { get; init; } = 0x7C5CFFFF;

    /// <summary>
    /// El acento sigue el color de la carátula en reproducción. Desactivado por defecto (1.0.6): el color
    /// elegido por el usuario manda salvo que active esta opción.
    /// </summary>
    public bool AccentFromArtwork { get; init; }
    public OrientationPreference Orientation { get; init; } = OrientationPreference.Auto;
    public bool ConfirmBeforeDelete { get; init; } = true;
    public bool ResumeLastSessionOnStart { get; init; } = true;
}

public interface ISettingsStore
{
    AppSettings Current { get; }

    ValueTask<Result> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Guarda con escritura atómica (temporal + reemplazo).</summary>
    ValueTask<Result> SaveAsync(AppSettings settings, CancellationToken cancellationToken);
}
