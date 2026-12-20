using System;

namespace MonshouNoMusic.Utils.Text;

/// <summary>
/// Caché de cadenas de duración por segundo entero. Godot exige <see cref="string"/> para
/// <c>Label.Text</c>; con esta caché cada etiqueta "m:ss" se crea UNA vez y después se reutiliza,
/// por lo que actualizar la barra de progreso cada frame no genera basura.
/// <para>Solo hilo principal.</para>
/// </summary>
public sealed class DurationLabelCache
{
    private readonly string?[] _positive;

    /// <param name="maxSeconds">Segundos cubiertos por la caché (por defecto 6 h).</param>
    public DurationLabelCache(int maxSeconds = 6 * 3600)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSeconds, 60);
        _positive = new string?[maxSeconds + 1];
    }

    public int MaxSeconds => _positive.Length - 1;

    /// <summary>Devuelve la etiqueta para <paramref name="seconds"/> (redondeo hacia abajo).</summary>
    public string Get(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        long index = (long)seconds;
        if (index >= _positive.Length)
        {
            return Create(seconds);
        }

        return _positive[index] ??= Create(index);
    }

    /// <summary>Pre-genera etiquetas (p. ej. durante la carga para la duración de la pista).</summary>
    public void Prewarm(int upToSeconds)
    {
        int max = Math.Min(upToSeconds, MaxSeconds);
        for (int i = 0; i <= max; i++)
        {
            _positive[i] ??= Create(i);
        }
    }

    private static string Create(double seconds)
    {
        Span<char> buffer = stackalloc char[TimeFormatter.MaxLength];
        return TimeFormatter.TryFormat(seconds, buffer, out int written) ? new string(buffer[..written]) : "0:00";
    }
}
