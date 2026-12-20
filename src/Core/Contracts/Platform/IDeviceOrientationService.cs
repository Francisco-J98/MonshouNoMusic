using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Platform;

/// <summary>
/// Orientación del dispositivo combinando <c>DisplayServer.ScreenGetOrientation</c> /
/// <c>DisplayServer.OrientationChanged</c> y la gravedad del acelerómetro
/// (<c>Input.GetGravity()</c>) con histéresis.
/// </summary>
public interface IDeviceOrientationService
{
    OrientationPreference Preference { get; set; }

    LayoutMode CurrentLayout { get; }

    /// <summary>Evalúa sensores y aplica cambios de layout si procede. Zero-GC; llamado en <c>_Process</c>.</summary>
    void Update(double deltaSeconds);
}
