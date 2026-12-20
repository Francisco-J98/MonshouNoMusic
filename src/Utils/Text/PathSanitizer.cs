using System;

namespace MonshouNoMusic.Utils.Text;

/// <summary>
/// Saneado de nombres de fichero válido en Windows, Linux, macOS y Android (incluye FAT32/exFAT
/// de tarjetas SD). Opera sobre <see cref="Span{T}"/>: no asigna.
/// </summary>
public static class PathSanitizer
{
    /// <summary>Longitud máxima segura en caracteres para un nombre (sin ruta).</summary>
    public const int MaxFileNameLength = 180;

    private const char Replacement = '_';

    private static readonly string[] s_reservedWindowsNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>Indica si el carácter es inválido en algún sistema de ficheros soportado.</summary>
    public static bool IsInvalidFileNameChar(char c) =>
        c < 0x20 || c == 0x7F || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';

    /// <summary>Comprueba si un nombre de fichero (sin ruta) es válido tal cual.</summary>
    public static bool IsValidFileName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || name.Length > MaxFileNameLength)
        {
            return false;
        }

        if (name[^1] is '.' or ' ' || name[0] == ' ')
        {
            return false;
        }

        if (name is "." or "..")
        {
            return false;
        }

        foreach (char c in name)
        {
            if (IsInvalidFileNameChar(c))
            {
                return false;
            }
        }

        return !IsReservedWindowsName(name);
    }

    /// <summary>
    /// Escribe en <paramref name="destination"/> una versión saneada de <paramref name="name"/>:
    /// reemplaza caracteres inválidos, colapsa espacios, recorta espacios/puntos finales, evita
    /// nombres reservados de Windows y limita la longitud.
    /// </summary>
    /// <returns><c>false</c> si el resultado queda vacío o no cabe en el destino.</returns>
    public static bool TrySanitizeFileName(ReadOnlySpan<char> name, Span<char> destination, out int charsWritten)
    {
        charsWritten = 0;
        ReadOnlySpan<char> trimmed = name.Trim();
        int limit = Math.Min(destination.Length, MaxFileNameLength);
        int pos = 0;
        bool lastWasSpace = false;

        for (int i = 0; i < trimmed.Length && pos < limit; i++)
        {
            char c = trimmed[i];
            if (char.IsWhiteSpace(c))
            {
                if (lastWasSpace)
                {
                    continue;
                }

                c = ' ';
                lastWasSpace = true;
            }
            else
            {
                lastWasSpace = false;
                if (IsInvalidFileNameChar(c))
                {
                    c = Replacement;
                }
            }

            // No partir pares sustitutos al truncar.
            if (char.IsHighSurrogate(c) && pos == limit - 1)
            {
                break;
            }

            destination[pos++] = c;
        }

        while (pos > 0 && destination[pos - 1] is ' ' or '.')
        {
            pos--;
        }

        if (pos == 0)
        {
            return false;
        }

        if (destination[..pos] is "." or ".." )
        {
            return false;
        }

        if (IsReservedWindowsName(destination[..pos]))
        {
            if (pos >= limit)
            {
                return false;
            }

            destination[pos++] = Replacement;
        }

        charsWritten = pos;
        return true;
    }

    /// <summary>Variante que asigna el resultado (solo para operaciones de usuario, no hot-path).</summary>
    public static string? SanitizeFileName(ReadOnlySpan<char> name)
    {
        Span<char> buffer = stackalloc char[MaxFileNameLength];
        return TrySanitizeFileName(name, buffer, out int written) ? new string(buffer[..written]) : null;
    }

    /// <summary>Detecta CON, PRN, AUX, NUL, COM1-9, LPT1-9 (con o sin extensión).</summary>
    public static bool IsReservedWindowsName(ReadOnlySpan<char> name)
    {
        int dot = name.IndexOf('.');
        ReadOnlySpan<char> stem = (dot >= 0 ? name[..dot] : name).TrimEnd(' ');
        if (stem.Length is < 3 or > 4)
        {
            return false;
        }

        foreach (string reserved in s_reservedWindowsNames)
        {
            if (stem.Equals(reserved, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
