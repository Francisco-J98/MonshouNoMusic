using System;

namespace MonshouNoMusic.UI.Layout;

/// <summary>Orientación física deseada para la pantalla.</summary>
public enum PhysicalOrientation : byte
{
    Unknown = 0,
    Portrait = 1,
    Landscape = 2,
}

/// <summary>
/// Fusión de sensores con histéresis para la rotación automática en Android (puro, sin Godot):
/// <list type="bullet">
/// <item><b>Señal primaria: gravedad</b> (<c>Input.GetGravity()</c>, m/s², ya rotada por Godot a
/// coordenadas de pantalla; requiere <c>input_devices/sensors/enable_gravity=true</c>). Veta los cambios
/// cuando el teléfono está casi plano (|z| ≥ 80 % de g, p. ej. sobre la mesa) o en movimiento brusco
/// (módulo lejos de 9,8). Un eje X dominante (≥ 1,35× Y, ≈ 53°) indica que el dispositivo está girado
/// 90° respecto a la pantalla actual.</item>
/// <item><b>Respaldo</b>: <c>DisplayServer.OrientationChanged</c> (<c>SensorOrientation</c>). En Android
/// Godot lo emite desde <c>onConfigurationChanged</c>, es decir, refleja la orientación <i>de la pantalla</i>
/// y no la física: con la orientación fijada por la app nunca cambia. Por eso solo se usa si no hay
/// gravedad, y nunca anula a la gravedad (error de la 1.0.0: la anulaba y la rotación no funcionaba).</item>
/// <item><b>Histéresis temporal</b>: la orientación candidata debe mantenerse estable
/// <see cref="HoldSeconds"/> antes de aplicarse; evita parpadeos al caminar o en el coche.</item>
/// </list>
/// </summary>
public struct OrientationDecider
{
    public const float HoldSeconds = 0.45f;
    public const float Gravity = 9.80665f;
    public const float FlatRatio = 0.8f;
    public const float DominanceRatio = 1.35f;

    private PhysicalOrientation _candidate;
    private float _held;

    /// <summary>Último valor recibido del evento de orientación del sistema.</summary>
    public PhysicalOrientation SensorEvent { get; set; }

    /// <summary>
    /// Evalúa un frame. Devuelve la orientación a aplicar cuando el candidato ha sido estable el tiempo
    /// requerido y difiere de <paramref name="screenIsLandscape"/>; si no, <see cref="PhysicalOrientation.Unknown"/>.
    /// </summary>
    public PhysicalOrientation Update(float gx, float gy, float gz, bool screenIsLandscape, float deltaSeconds)
    {
        PhysicalOrientation candidate = Classify(gx, gy, gz, screenIsLandscape, SensorEvent);
        PhysicalOrientation current = screenIsLandscape ? PhysicalOrientation.Landscape : PhysicalOrientation.Portrait;
        if (candidate == PhysicalOrientation.Unknown || candidate == current)
        {
            _candidate = PhysicalOrientation.Unknown;
            _held = 0f;
            return PhysicalOrientation.Unknown;
        }

        if (candidate != _candidate)
        {
            _candidate = candidate;
            _held = 0f;
        }

        _held += Math.Max(0f, deltaSeconds);
        if (_held < HoldSeconds)
        {
            return PhysicalOrientation.Unknown;
        }

        _held = 0f;
        _candidate = PhysicalOrientation.Unknown;
        return candidate;
    }

    /// <summary>Clasificación instantánea (sin histéresis temporal).</summary>
    public static PhysicalOrientation Classify(float gx, float gy, float gz, bool screenIsLandscape, PhysicalOrientation sensorEvent)
    {
        float magnitude = MathF.Sqrt((gx * gx) + (gy * gy) + (gz * gz));
        bool hasGravity = magnitude > 1f;
        if (hasGravity)
        {
            // Plano o en aceleración fuerte: no se decide nada.
            if (MathF.Abs(gz) >= FlatRatio * magnitude || magnitude < 0.6f * Gravity || magnitude > 1.4f * Gravity)
            {
                return PhysicalOrientation.Unknown;
            }
        }

        if (!hasGravity)
        {
            // Sin sensor de gravedad (desactivado o ausente): solo queda el evento del sistema.
            return sensorEvent;
        }

        float ax = MathF.Abs(gx);
        float ay = MathF.Abs(gy);
        bool rotatedRelativeToScreen;
        if (ax >= ay * DominanceRatio)
        {
            rotatedRelativeToScreen = true;
        }
        else if (ay >= ax * DominanceRatio)
        {
            rotatedRelativeToScreen = false;
        }
        else
        {
            return PhysicalOrientation.Unknown; // zona muerta diagonal (histéresis angular)
        }

        bool landscape = screenIsLandscape ^ rotatedRelativeToScreen;
        return landscape ? PhysicalOrientation.Landscape : PhysicalOrientation.Portrait;
    }
}
