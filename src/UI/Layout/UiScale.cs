using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Platform;

namespace MonshouNoMusic.UI.Layout;

/// <summary>
/// Escalado independiente de la densidad: 1 unidad de canvas = 1 dp.
/// <para>Con <c>stretch/mode = canvas_items</c> y <c>aspect = expand</c>, Godot escala por
/// <c>min(ventana / tamaño base)</c>. Fijando el tamaño base a <c>ventana_px / densidad</c> en cada
/// cambio de tamaño o DPI, la escala efectiva es exactamente la densidad del dispositivo y la UI
/// <b>refluye</b> (no se estira): un botón de 48 unidades mide 48 dp en un móvil de 2,75× y en un
/// monitor de 1×. Los textos se rasterizan a la resolución final (nítidos).</para>
/// </summary>
public sealed partial class UiScale : Node
{
    private Window? _root;
    private Vector2I _lastWindow;
    private float _lastDensity;

    /// <summary>Densidad aplicada (píxeles físicos por dp).</summary>
    public static float Density { get; private set; } = 1f;

    /// <summary>Multiplicador de accesibilidad (1 = normal).</summary>
    public static float UserScale { get; set; } = 1f;

    public IPlatformServices? Platform { get; set; }

    public override void _Ready()
    {
        _root = GetTree().Root;
        _root.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        _root.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
        _root.SizeChanged += Apply;
        _root.DpiChanged += Apply;
        Apply();
    }

    public override void _ExitTree()
    {
        if (_root is not null && IsInstanceValid(_root))
        {
            _root.SizeChanged -= Apply;
            _root.DpiChanged -= Apply;
        }
    }

    /// <summary>Densidad del dispositivo: Android = dpi/160 (o la del plugin); desktop = escala del SO o dpi/96.</summary>
    public static float ComputeDensity(IPlatformServices? platform)
    {
        float density;
        if (platform is { IsMobile: true })
        {
            density = platform.DisplayScale;
        }
        else
        {
            float osScale = DisplayServer.ScreenGetScale();
            int dpi = DisplayServer.ScreenGetDpi();
            float fromDpi = dpi > 0 ? MathF.Round(dpi / 96f * 4f) / 4f : 1f;
            density = Math.Max(osScale > 0 ? osScale : 1f, fromDpi);
        }

        if (!float.IsFinite(density) || density <= 0f)
        {
            density = 1f;
        }

        return Math.Clamp(density * UserScale, 0.75f, 4f);
    }

    /// <summary>Recalcula (también se puede llamar tras cambiar <see cref="UserScale"/>).</summary>
    public void Apply()
    {
        if (_root is null)
        {
            return;
        }

        Vector2I window = DisplayServer.WindowGetSize();
        if (window.X <= 0 || window.Y <= 0)
        {
            window = _root.Size;
        }

        float density = ComputeDensity(Platform);
        if (window == _lastWindow && Math.Abs(density - _lastDensity) < 0.001f)
        {
            return;
        }

        _lastWindow = window;
        _lastDensity = density;
        Density = density;
        var baseSize = new Vector2I(
            Math.Max(1, (int)MathF.Round(window.X / density)),
            Math.Max(1, (int)MathF.Round(window.Y / density)));
        if (_root.ContentScaleSize != baseSize)
        {
            _root.ContentScaleSize = baseSize;
        }
    }
}
