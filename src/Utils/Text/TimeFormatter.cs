using System;

namespace MonshouNoMusic.Utils.Text;

/// <summary>Formateo de duraciones <c>m:ss</c> / <c>h:mm:ss</c> sin asignaciones.</summary>
public static class TimeFormatter
{
    /// <summary>Longitud máxima producida ("-9999:59:59").</summary>
    public const int MaxLength = 12;

    /// <summary>Formatea segundos a <c>m:ss</c> (o <c>h:mm:ss</c> si ≥ 1 h). Valores no finitos → "0:00".</summary>
    public static bool TryFormat(double seconds, Span<char> destination, out int charsWritten)
    {
        charsWritten = 0;
        if (!double.IsFinite(seconds))
        {
            seconds = 0;
        }

        bool negative = seconds < 0;
        long total = (long)Math.Floor(Math.Abs(seconds));
        if (total > 9999L * 3600 + 3599)
        {
            total = 9999L * 3600 + 3599;
        }

        long hours = total / 3600;
        int minutes = (int)(total / 60 % 60);
        int secs = (int)(total % 60);
        int pos = 0;

        if (negative && total > 0)
        {
            if (destination.Length < 1)
            {
                return false;
            }

            destination[pos++] = '-';
        }

        if (hours > 0)
        {
            if (!hours.TryFormat(destination[pos..], out int w, default, System.Globalization.CultureInfo.InvariantCulture))
            {
                return false;
            }

            pos += w;
            if (!TryWrite2(destination, ref pos, ':', minutes))
            {
                return false;
            }
        }
        else
        {
            if (!minutes.TryFormat(destination[pos..], out int w, default, System.Globalization.CultureInfo.InvariantCulture))
            {
                return false;
            }

            pos += w;
        }

        if (!TryWrite2(destination, ref pos, ':', secs))
        {
            return false;
        }

        charsWritten = pos;
        return true;
    }

    private static bool TryWrite2(Span<char> destination, ref int pos, char separator, int value)
    {
        if (destination.Length - pos < 3)
        {
            return false;
        }

        destination[pos++] = separator;
        destination[pos++] = (char)('0' + (value / 10));
        destination[pos++] = (char)('0' + (value % 10));
        return true;
    }
}
