using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Utils.Time;

/// <summary>Reloj monotónico de alta resolución (no afectado por cambios de hora del sistema).</summary>
public static class MonotonicClock
{
    private static readonly double s_tickToSeconds = 1.0 / Stopwatch.Frequency;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Now() => Stopwatch.GetTimestamp();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SecondsSince(long timestamp) => (Stopwatch.GetTimestamp() - timestamp) * s_tickToSeconds;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToSeconds(long ticks) => ticks * s_tickToSeconds;

    public static TimeSpan ElapsedSince(long timestamp) => Stopwatch.GetElapsedTime(timestamp);
}

/// <summary>
/// Limitador de frecuencia acumulativo (p. ej. visualizador a 60/120 FPS independiente del
/// frame-rate de render, o refresco de notificación Android a 1 Hz). Struct mutable, sin asignaciones.
/// </summary>
public struct RateLimiter
{
    private double _interval;
    private double _accumulator;

    public RateLimiter(double hz)
    {
        SetRate(hz);
    }

    public readonly double IntervalSeconds => _interval;

    public void SetRate(double hz)
    {
        _interval = hz > 0 ? 1.0 / hz : 0;
        _accumulator = 0;
    }

    /// <summary>Acumula <paramref name="deltaSeconds"/> y devuelve <c>true</c> si toca ejecutar.</summary>
    public bool Tick(double deltaSeconds)
    {
        if (_interval <= 0)
        {
            return true;
        }

        _accumulator += deltaSeconds;
        if (_accumulator < _interval)
        {
            return false;
        }

        // Evita "ráfagas" tras un parón (p. ej. app en segundo plano).
        _accumulator = _accumulator >= _interval * 2 ? 0 : _accumulator - _interval;
        return true;
    }

    public void Reset() => _accumulator = 0;
}
