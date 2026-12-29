using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.UI.Shell;

namespace MonshouNoMusic.UI.Controls;

/// <summary>Estilo de dibujo del visualizador.</summary>
public enum SpectrumStyle : byte
{
    Bars = 0,
    Mirror = 1,
    Wave = 2,
}

/// <summary>
/// Visualizador de espectro FFT (bandas logarítmicas del <see cref="ISpectrumProvider"/>) a 60/120 FPS.
/// <b>Zero-GC</b>: buffers de magnitudes, picos y puntos preasignados; dibujo con <c>DrawRect</c>,
/// <c>DrawCircle</c> y <c>DrawPolyline(ReadOnlySpan)</c>; colores como structs. Limita su frecuencia de
/// actualización a <see cref="TargetFps"/> y se detiene cuando no es visible (ahorro de batería).
/// </summary>
[GlobalClass]
public sealed partial class SpectrumView : ThemedControl
{
    private float[] _magnitudes = new float[48];
    private float[] _peaks = new float[48];
    private Vector2[] _points = new Vector2[50];
    private int _bands;
    private double _accumulator;

    public SpectrumView()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(0, 96);
    }

    [Export] public SpectrumStyle Style { get; set; } = SpectrumStyle.Bars;

    [Export(PropertyHint.Range, "15,144,1")] public int TargetFps { get; set; } = 60;

    /// <summary>Bandas a dibujar (se reagrupan desde las del proveedor).</summary>
    [Export(PropertyHint.Range, "8,96,1")] public int BarCount { get; set; } = 48;

    /// <summary>Último valor medio (para animaciones auxiliares, p. ej. pulso de la carátula).</summary>
    public float Energy { get; private set; }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (!IsVisibleInTree())
        {
            return;
        }

        _accumulator += delta;
        double interval = 1.0 / Math.Clamp(TargetFps, 15, 144);
        if (_accumulator < interval)
        {
            return;
        }

        float step = (float)_accumulator;
        _accumulator = 0;
        ISpectrumProvider? provider = UiContext.Current?.Spectrum;
        int bars = Math.Clamp(BarCount, 8, 96);
        EnsureCapacity(Math.Max(bars, provider?.BandCount ?? bars));
        if (provider is null)
        {
            Array.Clear(_magnitudes);
            _bands = bars;
        }
        else
        {
            _bands = provider.ReadMagnitudes(_magnitudes.AsSpan(0, Math.Min(_magnitudes.Length, provider.BandCount)), step);
        }

        float sum = 0;
        float fall = step * 0.6f;
        int n = Math.Min(_bands, _peaks.Length);
        for (int i = 0; i < n; i++)
        {
            float m = Math.Clamp(_magnitudes[i], 0f, 1f);
            _magnitudes[i] = m;
            sum += m;
            _peaks[i] = m >= _peaks[i] ? m : Math.Max(m, _peaks[i] - fall);
        }

        Energy = n > 0 ? sum / n : 0;
        QueueRedraw();
    }

    private void EnsureCapacity(int bands)
    {
        if (_magnitudes.Length >= bands)
        {
            return;
        }

        // Solo si cambia el número de bandas del proveedor (no en estado estable).
        _magnitudes = new float[bands];
        _peaks = new float[bands];
        _points = new Vector2[bands + 2];
    }

    public override void _Draw()
    {
        int n = Math.Min(_bands, _magnitudes.Length);
        Vector2 size = Size;
        if (n <= 0 || size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        Color accent = UiPalette.Accent;
        Color tip = accent.Lerp(UiPalette.OnBackground, 0.35f);
        float slot = size.X / n;
        float barWidth = MathF.Max(1f, slot * 0.62f);
        switch (Style)
        {
            case SpectrumStyle.Mirror:
                {
                    float mid = size.Y * 0.5f;
                    for (int i = 0; i < n; i++)
                    {
                        float h = MathF.Max(1.5f, _magnitudes[i] * mid);
                        float x = (i * slot) + ((slot - barWidth) * 0.5f);
                        DrawRect(new Rect2(x, mid - h, barWidth, h * 2f), accent.Lerp(tip, _magnitudes[i]));
                    }

                    break;
                }

            case SpectrumStyle.Wave:
                {
                    Span<Vector2> pts = _points.AsSpan(0, n);
                    for (int i = 0; i < n; i++)
                    {
                        pts[i] = new Vector2((i + 0.5f) * slot, size.Y - (_magnitudes[i] * size.Y * 0.92f) - 2f);
                    }

                    DrawPolyline(pts, accent, 3f, true);
                    break;
                }

            default:
                for (int i = 0; i < n; i++)
                {
                    float h = MathF.Max(2f, _magnitudes[i] * size.Y);
                    float x = (i * slot) + ((slot - barWidth) * 0.5f);
                    DrawRect(new Rect2(x, size.Y - h, barWidth, h), accent.Lerp(tip, _magnitudes[i]));
                    float peakY = size.Y - (_peaks[i] * size.Y) - 3f;
                    DrawRect(new Rect2(x, MathF.Max(0, peakY), barWidth, 2f), tip);
                }

                break;
        }
    }
}
