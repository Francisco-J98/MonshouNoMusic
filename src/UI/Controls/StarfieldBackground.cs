using System;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Shell;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Fondo del tema Estelar: campo de estrellas estático y tenue sobre dos nebulosas casi imperceptibles.
/// Las posiciones se generan una vez con una semilla fija (mismo cielo en cada arranque) y solo se redibuja
/// al cambiar de tamaño: coste cero por frame. Se oculta en el resto de temas.
/// </summary>
[GlobalClass]
public sealed partial class StarfieldBackground : Control
{
    private const int StarCount = 140;

    // x, y normalizados (0–1), radio (dp) y opacidad.
    private static readonly Vector4[] Stars = BuildStars();

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Resized += QueueRedraw;
        Visible = false;
    }

    public override void _Process(double delta)
    {
        bool want = UiContext.Current?.Theme.EffectiveMode == ThemeMode.Stellar;
        if (Visible != want)
        {
            Visible = want;
        }
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        if (size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        // Nebulosas: dos manchas grandes, índigo y verde azulado, a menos del 4 % de opacidad.
        float big = MathF.Max(size.X, size.Y);
        Nebula(new Vector2(size.X * 0.82f, size.Y * 0.12f), big * 0.45f, new Color(0.35f, 0.38f, 0.95f, 0.045f));
        Nebula(new Vector2(size.X * 0.10f, size.Y * 0.88f), big * 0.38f, new Color(0.20f, 0.65f, 0.75f, 0.032f));

        foreach (Vector4 s in Stars)
        {
            var color = new Color(0.86f, 0.89f, 1f, s.W);
            DrawCircle(new Vector2(s.X * size.X, s.Y * size.Y), s.Z, color, true, -1f, true);
        }
    }

    /// <summary>Mancha difusa: círculos concéntricos superpuestos (más densa en el centro, sin borde visible).</summary>
    private void Nebula(Vector2 center, float radius, Color color)
    {
        const int Rings = 10;
        var ring = color with { A = color.A / Rings };
        for (int i = 0; i < Rings; i++)
        {
            float t = 1f - (i / (float)Rings);
            DrawCircle(center, radius * t * t, ring, true, -1f, true);
        }
    }

    private static Vector4[] BuildStars()
    {
        uint state = 0x5EED1234u;
        float Next()
        {
            // xorshift32 determinista (decorativo, no criptográfico).
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 0xFFFFFF) / (float)0x1000000;
        }

        var stars = new Vector4[StarCount];
        for (int i = 0; i < stars.Length; i++)
        {
            // La mayoría diminutas y apagadas; unas pocas algo más brillantes.
            bool bright = Next() >= 0.85f;
            float radius = bright ? 1.0f + (Next() * 0.6f) : 0.5f + (Next() * 0.5f);
            float alpha = bright ? 0.40f + (Next() * 0.25f) : 0.10f + (Next() * 0.25f);
            stars[i] = new Vector4(Next(), Next(), radius, alpha);
        }

        return stars;
    }
}
