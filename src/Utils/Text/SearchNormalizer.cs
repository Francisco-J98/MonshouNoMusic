using System;

namespace MonshouNoMusic.Utils.Text;

/// <summary>
/// Normaliza texto para búsqueda: minúsculas invariantes, elimina diacríticos latinos comunes
/// (á→a, ñ→n, ü→u, ç→c, ß→ss…), colapsa espacios y descarta puntuación.
/// Sin asignaciones; la misma función se usa al indexar (SQLite) y al buscar.
/// </summary>
public static class SearchNormalizer
{
    /// <summary>
    /// Normaliza <paramref name="source"/> en <paramref name="destination"/>.
    /// El destino debe tener al menos <c>source.Length * 2</c> para el peor caso (ß/æ/œ).
    /// </summary>
    public static int Normalize(ReadOnlySpan<char> source, Span<char> destination)
    {
        int pos = 0;
        bool pendingSpace = false;
        foreach (char raw in source)
        {
            char c = char.ToLowerInvariant(raw);
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSpace && pos > 0)
                {
                    if (pos >= destination.Length)
                    {
                        break;
                    }

                    destination[pos++] = ' ';
                }

                pendingSpace = false;
                ReadOnlySpan<char> folded = FoldMultiple(c);
                if (folded.IsEmpty)
                {
                    if (pos >= destination.Length)
                    {
                        break;
                    }

                    destination[pos++] = FoldSingle(c);
                }
                else
                {
                    if (pos + folded.Length > destination.Length)
                    {
                        break;
                    }

                    folded.CopyTo(destination[pos..]);
                    pos += folded.Length;
                }
            }
            else if (pos > 0)
            {
                pendingSpace = true;
            }
        }

        return pos;
    }

    /// <summary>Variante que asigna (indexado en segundo plano, no hot-path).</summary>
    public static string Normalize(string? source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return string.Empty;
        }

        Span<char> buffer = source.Length <= 256 ? stackalloc char[source.Length * 2] : new char[source.Length * 2];
        int written = Normalize(source.AsSpan(), buffer);
        return new string(buffer[..written]);
    }

    /// <summary>Plegados que producen más de un carácter (literales estáticos: sin asignación).</summary>
    private static ReadOnlySpan<char> FoldMultiple(char c) => c switch
    {
        'ß' => "ss",
        'æ' => "ae",
        'œ' => "oe",
        'þ' => "th",
        _ => default,
    };

    private static char FoldSingle(char c) => c switch
    {
        'à' or 'á' or 'â' or 'ã' or 'ä' or 'å' or 'ā' or 'ă' or 'ą' => 'a',
        'ç' or 'ć' or 'č' or 'ĉ' or 'ċ' => 'c',
        'ď' or 'đ' or 'ð' => 'd',
        'è' or 'é' or 'ê' or 'ë' or 'ē' or 'ė' or 'ę' or 'ě' => 'e',
        'ğ' or 'ĝ' or 'ġ' or 'ģ' => 'g',
        'ì' or 'í' or 'î' or 'ï' or 'ī' or 'į' or 'ı' => 'i',
        'ł' or 'ľ' or 'ĺ' or 'ļ' => 'l',
        'ñ' or 'ń' or 'ň' or 'ņ' => 'n',
        'ò' or 'ó' or 'ô' or 'õ' or 'ö' or 'ø' or 'ō' or 'ő' => 'o',
        'ŕ' or 'ř' => 'r',
        'ś' or 'š' or 'ş' or 'ș' => 's',
        'ť' or 'ţ' or 'ț' => 't',
        'ù' or 'ú' or 'û' or 'ü' or 'ū' or 'ů' or 'ű' or 'ų' => 'u',
        'ý' or 'ÿ' => 'y',
        'ź' or 'ż' or 'ž' => 'z',
        _ => c,
    };
}
