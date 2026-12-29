using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Platform;

/// <summary>Información y rutas de la plataforma actual.</summary>
public interface IPlatformServices
{
    PlatformKind Kind { get; }

    bool IsMobile { get; }

    bool IsDesktop { get; }

    /// <summary>Directorio persistente de datos (BD, ajustes). Ruta absoluta del SO.</summary>
    string DataDirectory { get; }

    /// <summary>Directorio de caché (miniaturas de carátulas). Puede ser purgado por el SO.</summary>
    string CacheDirectory { get; }

    string LogDirectory { get; }

    /// <summary>Versión de API de Android (0 en desktop).</summary>
    int AndroidApiLevel { get; }

    /// <summary>Densidad de pantalla en dp → px (1.0 en desktop estándar).</summary>
    float DisplayScale { get; }

    /// <summary>Abre los ajustes de la app en el sistema (para permisos denegados permanentemente).</summary>
    void OpenAppSettings();

    /// <summary>
    /// Android: envía la app a segundo plano sin cerrarla (la música sigue sonando), como hace el botón de
    /// inicio. <c>false</c> si la plataforma no lo admite.
    /// </summary>
    bool MoveToBackground();
}
