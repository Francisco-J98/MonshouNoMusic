using System;
using System.Text;

namespace MonshouNoMusic.Utils.Text;

/// <summary>Saneado de texto introducido por el usuario (tags, nombres de playlist, letras).</summary>
public static class TextSanitizer
{
    /// <summary>Quita controles (salvo saltos de línea en campos multilínea), normaliza CRLF y recorta.</summary>
    public static string Clean(string? value, int maxLength, bool multiline)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        for (int i = 0; i < value.Length && sb.Length < maxLength; i++)
        {
            char c = value[i];
            if (c == '\r')
            {
                if (multiline)
                {
                    sb.Append('\n');
                    if (i + 1 < value.Length && value[i + 1] == '\n')
                    {
                        i++;
                    }
                }
                else
                {
                    sb.Append(' ');
                }

                continue;
            }

            if (c == '\n' || c == '\t')
            {
                sb.Append(multiline && c == '\n' ? '\n' : ' ');
                continue;
            }

            if (char.IsControl(c) || c == '\uFEFF' || c == '\uFFFE' || c == '\uFFFF')
            {
                continue;
            }

            // Sustitutos sueltos producirían UTF-8 inválido.
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    if (sb.Length + 2 > maxLength)
                    {
                        break;
                    }

                    sb.Append(c).Append(value[i + 1]);
                    i++;
                }

                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString().Trim();
    }
}
