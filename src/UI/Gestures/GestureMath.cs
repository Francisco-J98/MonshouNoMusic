using System;

namespace MonshouNoMusic.UI.Gestures;

/// <summary>Tipo de gesto reconocido.</summary>
public enum GestureKind : byte
{
    None = 0,
    Tap = 1,
    DoubleTap = 2,
    LongPress = 3,
    SwipeLeft = 4,
    SwipeRight = 5,
    SwipeUp = 6,
    SwipeDown = 7,
}

/// <summary>Umbrales de gestos en dp (independientes de la densidad gracias a <see cref="Layout.UiScale"/>).</summary>
public static class GestureMath
{
    /// <summary>Movimiento máximo para seguir considerándose toque (slop táctil Android ≈ 8 dp).</summary>
    public const float TouchSlopDp = 10f;
    public const float SwipeMinDistanceDp = 56f;
    public const float SwipeMinVelocityDp = 380f;
    public const float LongPressSeconds = 0.5f;
    public const float DoubleTapSeconds = 0.3f;

    /// <summary>Clasifica el final de un arrastre.</summary>
    public static GestureKind ClassifyRelease(float dx, float dy, float elapsedSeconds, float velocityX, float velocityY)
    {
        float adx = MathF.Abs(dx);
        float ady = MathF.Abs(dy);
        if (adx <= TouchSlopDp && ady <= TouchSlopDp)
        {
            return elapsedSeconds >= LongPressSeconds ? GestureKind.LongPress : GestureKind.Tap;
        }

        bool horizontal = adx > ady * 1.2f;
        bool vertical = ady > adx * 1.2f;
        if (horizontal)
        {
            bool fast = MathF.Abs(velocityX) >= SwipeMinVelocityDp;
            if (adx >= SwipeMinDistanceDp || (fast && adx >= SwipeMinDistanceDp * 0.5f))
            {
                return dx < 0 ? GestureKind.SwipeLeft : GestureKind.SwipeRight;
            }
        }
        else if (vertical)
        {
            bool fast = MathF.Abs(velocityY) >= SwipeMinVelocityDp;
            if (ady >= SwipeMinDistanceDp || (fast && ady >= SwipeMinDistanceDp * 0.5f))
            {
                return dy < 0 ? GestureKind.SwipeUp : GestureKind.SwipeDown;
            }
        }

        return GestureKind.None;
    }

    /// <summary>Resistencia elástica para arrastres que siguen el dedo (p. ej. carátula): ~1/3 tras el umbral.</summary>
    public static float Rubber(float offset, float limit)
    {
        if (limit <= 0)
        {
            return 0;
        }

        float a = MathF.Abs(offset);
        float sign = MathF.Sign(offset);
        return a <= limit ? offset : sign * (limit + ((a - limit) / 3f));
    }
}
