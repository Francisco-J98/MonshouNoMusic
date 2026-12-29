using System;
using System.Globalization;

namespace MonshouNoMusic.Core.Logging;

/// <summary>Formatea un <see cref="LogEntry"/> a texto sin asignaciones.</summary>
public static class LogFormatter
{
    /// <summary>Longitud recomendada del buffer de destino.</summary>
    public const int RecommendedBufferLength = 360;

    /// <summary>
    /// Formato: <c>2026-12-18 15:26:19.123Z [INF] [Audio] #12 Mensaje</c>.
    /// </summary>
    /// <returns><c>true</c> si cupo completo en <paramref name="destination"/>.</returns>
    public static bool TryFormat(in LogEntry entry, Span<char> destination, out int charsWritten)
    {
        charsWritten = 0;
        DateTime ts = entry.TimestampUtc;
        if (!ts.TryFormat(destination, out int w, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
        {
            return false;
        }

        int pos = w;
        if (!TryAppend(destination, ref pos, "Z [")
            || !TryAppend(destination, ref pos, LogCategoryNames.Get(entry.Level))
            || !TryAppend(destination, ref pos, "] [")
            || !TryAppend(destination, ref pos, LogCategoryNames.Get(entry.Category))
            || !TryAppend(destination, ref pos, "] #"))
        {
            return false;
        }

        if (!entry.ThreadId.TryFormat(destination[pos..], out w, default, CultureInfo.InvariantCulture))
        {
            return false;
        }

        pos += w;
        if (!TryAppend(destination, ref pos, " ") || !TryAppend(destination, ref pos, entry.Message.AsSpan()))
        {
            return false;
        }

        if (entry.Message.WasTruncated && !TryAppend(destination, ref pos, "…"))
        {
            return false;
        }

        charsWritten = pos;
        return true;
    }

    private static bool TryAppend(Span<char> destination, ref int pos, scoped ReadOnlySpan<char> value)
    {
        if (!value.TryCopyTo(destination[pos..]))
        {
            return false;
        }

        pos += value.Length;
        return true;
    }
}
