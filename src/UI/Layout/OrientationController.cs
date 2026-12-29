using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Services;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Layout;

/// <summary>
/// Controlador de rotación y layout (implementa <see cref="IDeviceOrientationService"/>).
/// <list type="bullet">
/// <item><b>Auto (Android)</b>: fusiona <c>DisplayServer.OrientationChanged</c>
/// (<see cref="DisplayServer.SensorOrientation"/>) con <c>Input.GetGravity()</c> mediante
/// <see cref="OrientationDecider"/> (histéresis angular + temporal, veto en plano) y solicita
/// <see cref="DisplayServer.ScreenOrientation.Portrait"/> o <see cref="DisplayServer.ScreenOrientation.SensorLandscape"/>
/// (el SO elige el lado correcto del apaisado).</item>
/// <item><b>Forzar vertical / apaisado / modo coche</b>: fija la orientación de pantalla y desactiva sensores.</item>
/// <item><b>Desktop</b>: sin sensores; el layout se deriva del tamaño de la ventana (multipanel ≥ 900 dp).</item>
/// <item>Publica <see cref="LayoutChangedEvent"/> cuando cambia el <see cref="LayoutMode"/>.</item>
/// </list>
/// <see cref="Update"/> es Zero-GC (structs, sin cadenas ni Variant).
/// </summary>
public sealed class OrientationController : IDeviceOrientationService, IDisposable
{
    private readonly AppEventHub _events;
    private readonly Func<Vector2> _viewportSize;
    private readonly bool _mobile;
    private OrientationDecider _decider;
    private OrientationPreference _preference;
    private DisplayServer.ScreenOrientation _requested = (DisplayServer.ScreenOrientation)(-1);
    private bool _disposed;

    public OrientationController(AppEventHub events, bool isMobile, Func<Vector2> viewportSize, OrientationPreference preference)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _viewportSize = viewportSize ?? throw new ArgumentNullException(nameof(viewportSize));
        _mobile = isMobile;
        _preference = preference;
        Vector2 size = viewportSize();
        CurrentLayout = LayoutResolver.Resolve(_mobile, preference, size.X, size.Y);
        DisplayServer.OrientationChanged += OnSensorOrientation;
        ApplyScreenOrientation();
    }

    public OrientationPreference Preference
    {
        get => _preference;
        set
        {
            if (_preference == value)
            {
                return;
            }

            _preference = value;
            _decider = default;
            ApplyScreenOrientation();
            Evaluate();
            Logger.Info(LogCategory.UI, $"Preferencia de orientación: {value}");
        }
    }

    public LayoutMode CurrentLayout { get; private set; }

    /// <summary>Último evento del sensor de orientación del sistema.</summary>
    public PhysicalOrientation LastSensorEvent => _decider.SensorEvent;

    public void Update(double deltaSeconds)
    {
        if (_mobile && _preference == OrientationPreference.Auto)
        {
            Vector2 size = _viewportSize();
            bool screenLandscape = size.X > size.Y;
            Vector3 g = Input.GetGravity();
            PhysicalOrientation wanted = _decider.Update(g.X, g.Y, g.Z, screenLandscape, (float)deltaSeconds);
            if (wanted != PhysicalOrientation.Unknown)
            {
                Request(wanted == PhysicalOrientation.Landscape
                    ? DisplayServer.ScreenOrientation.SensorLandscape
                    : DisplayServer.ScreenOrientation.Portrait);
            }
        }

        Evaluate();
    }

    /// <summary>Recalcula el layout con el tamaño actual (llamar también tras <c>SizeChanged</c>).</summary>
    public void Evaluate()
    {
        Vector2 size = _viewportSize();
        if (size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        LayoutMode layout = LayoutResolver.Resolve(_mobile, _preference, size.X, size.Y);
        if (layout == CurrentLayout)
        {
            return;
        }

        LayoutMode previous = CurrentLayout;
        CurrentLayout = layout;
        _events.LayoutChanged.Publish(new LayoutChangedEvent(previous, layout));
    }

    private void OnSensorOrientation(DisplayServer.SensorOrientation orientation)
    {
        _decider.SensorEvent = orientation switch
        {
            DisplayServer.SensorOrientation.Portrait => PhysicalOrientation.Portrait,
            DisplayServer.SensorOrientation.Landscape => PhysicalOrientation.Landscape,
            _ => PhysicalOrientation.Unknown,
        };
    }

    private void ApplyScreenOrientation()
    {
        if (!_mobile)
        {
            return;
        }

        switch (_preference)
        {
            case OrientationPreference.ForcePortrait:
                Request(DisplayServer.ScreenOrientation.Portrait);
                break;
            case OrientationPreference.ForceLandscape:
            case OrientationPreference.CarMode:
                Request(DisplayServer.ScreenOrientation.SensorLandscape);
                break;
            default:
                // Auto: se parte de la orientación actual y los sensores deciden después.
                Vector2 size = _viewportSize();
                Request(size.X > size.Y ? DisplayServer.ScreenOrientation.SensorLandscape : DisplayServer.ScreenOrientation.Portrait);
                break;
        }
    }

    private void Request(DisplayServer.ScreenOrientation orientation)
    {
        if (orientation == _requested)
        {
            return;
        }

        _requested = orientation;
        DisplayServer.ScreenSetOrientation(orientation);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisplayServer.OrientationChanged -= OnSensorOrientation;
    }
}
