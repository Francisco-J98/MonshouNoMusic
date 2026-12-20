using System;

namespace MonshouNoMusic.UI.Virtualization;

/// <summary>Cálculos puros de la lista virtualizada (rango visible, límites de scroll). Sin asignaciones.</summary>
public static class VirtualListMath
{
    /// <summary>Altura total del contenido.</summary>
    public static double ContentHeight(int count, float rowHeight) => Math.Max(0, count) * (double)rowHeight;

    /// <summary>Desplazamiento máximo válido.</summary>
    public static double MaxScroll(int count, float rowHeight, float viewportHeight) =>
        Math.Max(0d, ContentHeight(count, rowHeight) - viewportHeight);

    public static double ClampScroll(double scroll, int count, float rowHeight, float viewportHeight) =>
        Math.Clamp(double.IsFinite(scroll) ? scroll : 0d, 0d, MaxScroll(count, rowHeight, viewportHeight));

    /// <summary>Número de filas que hacen falta en el pool para cubrir el viewport (+ margen).</summary>
    public static int PoolSize(float viewportHeight, float rowHeight, int overscan) =>
        rowHeight <= 0 ? 0 : (int)Math.Ceiling(Math.Max(0f, viewportHeight) / rowHeight) + 1 + (2 * Math.Max(0, overscan));

    /// <summary>Rango [first, lastExclusive) de índices a mostrar.</summary>
    public static void VisibleRange(double scroll, float viewportHeight, float rowHeight, int count, int overscan, out int first, out int lastExclusive)
    {
        if (count <= 0 || rowHeight <= 0)
        {
            first = 0;
            lastExclusive = 0;
            return;
        }

        // Se acota en double antes de convertir a int: un desplazamiento fuera de rango (rebote elástico,
        // NaN, valores enormes) muestra siempre la última página en lugar de un rango vacío o desbordado.
        double clamped = double.IsNaN(scroll) ? 0d : Math.Clamp(scroll, 0d, MaxScroll(count, rowHeight, viewportHeight));
        double viewport = Math.Max(0f, viewportHeight);
        int top = (int)Math.Min(count, Math.Floor(clamped / rowHeight));
        int bottom = (int)Math.Min(count, Math.Ceiling((clamped + viewport) / rowHeight));
        first = Math.Clamp(top - overscan, 0, count);
        lastExclusive = Math.Clamp(bottom + overscan, first, count);
    }

    /// <summary>Desplazamiento mínimo para que <paramref name="index"/> sea completamente visible.</summary>
    public static double ScrollToReveal(double scroll, int index, float rowHeight, float viewportHeight)
    {
        double top = index * (double)rowHeight;
        double bottom = top + rowHeight;
        if (top < scroll)
        {
            return top;
        }

        return bottom > scroll + viewportHeight ? bottom - viewportHeight : scroll;
    }
}

/// <summary>
/// Scroll cinético (inercia exponencial + rebote elástico en bordes). Struct mutable sin asignaciones;
/// lo usa la lista virtualizada en <c>_Process</c>.
/// </summary>
public struct KineticScroller
{
    /// <summary>Fracción de velocidad conservada por segundo (0,05 ⇒ frenado suave tipo Android).</summary>
    public const double FrictionPerSecond = 0.045;
    public const double MinVelocity = 8.0;
    public const double MaxVelocity = 12000.0;
    public const double SpringStiffness = 18.0;

    public double Position;
    public double Velocity;

    public readonly bool IsMoving => Math.Abs(Velocity) > MinVelocity;

    public void Fling(double velocity) => Velocity = Math.Clamp(velocity, -MaxVelocity, MaxVelocity);

    public void Stop() => Velocity = 0;

    /// <summary>Avanza la simulación. Devuelve <c>true</c> mientras siga habiendo movimiento.</summary>
    public bool Step(double delta, double maxScroll)
    {
        if (delta <= 0)
        {
            return IsMoving;
        }

        bool outOfBounds = Position < 0 || Position > maxScroll;
        if (outOfBounds)
        {
            // Muelle crítico hacia el borde más cercano.
            double edge = Position < 0 ? 0 : maxScroll;
            double t = 1 - Math.Exp(-SpringStiffness * delta);
            Position += (edge - Position) * t;
            Velocity *= Math.Pow(FrictionPerSecond * 0.01, delta);
            if (Math.Abs(edge - Position) < 0.5)
            {
                Position = edge;
                Velocity = 0;
                return false;
            }

            return true;
        }

        if (!IsMoving)
        {
            Velocity = 0;
            return false;
        }

        Position += Velocity * delta;
        Velocity *= Math.Pow(FrictionPerSecond, delta);
        if (Position < 0 || Position > maxScroll)
        {
            // Pequeño sobrepaso permitido y después rebote.
            double overshoot = Position < 0 ? -Position : Position - maxScroll;
            if (overshoot > 48)
            {
                Position = Position < 0 ? -48 : maxScroll + 48;
                Velocity = 0;
            }
        }

        return true;
    }
}
