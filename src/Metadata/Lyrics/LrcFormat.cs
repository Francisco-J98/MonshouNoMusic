using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MonshouNoMusic.Core.Contracts.Metadata;

namespace MonshouNoMusic.Metadata.Lyrics;

/// <summary>
/// Parser/serializador de letras LRC. Soporta: varias marcas por línea (<c>[00:12.00][01:30.50]texto</c>),
/// precisión de segundos, centésimas o milésimas (y el separador <c>:</c> de algunos editores),
/// etiquetas <c>[ti:] [ar:] [al:] [offset:]</c>, LRC "mejorado" (marcas por palabra <c>&lt;mm:ss.xx&gt;</c>,
/// que se eliminan del texto) y ficheros sin marcas (letra sin sincronizar).
/// </summary>
public static class LrcFormat
{
    public const int MaxFileBytes = 1 << 20;
    private const int MaxLines = 20000;
    private const int MaxStampLength = 16;

    public static LyricsDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var synced = new List<LyricsLine>(64);
        var plain = new List<LyricsLine>(64);
        string title = string.Empty, artist = string.Empty, album = string.Empty;
        double offsetSeconds = 0;
        int lineCount = 0;
        Span<double> stamps = stackalloc double[32];

        foreach (ReadOnlySpan<char> rawLine in text.AsSpan().EnumerateLines())
        {
            if (++lineCount > MaxLines)
            {
                break;
            }

            ReadOnlySpan<char> line = rawLine.Trim();
            if (line.IsEmpty)
            {
                continue;
            }

            int stampCount = 0;
            bool isTag = false;
            while (line.Length > 0 && line[0] == '[')
            {
                int close = line.IndexOf(']');
                if (close < 0)
                {
                    break;
                }

                ReadOnlySpan<char> inner = line[1..close];
                if (TryParseTimestamp(inner, out double seconds))
                {
                    if (stampCount < stamps.Length)
                    {
                        stamps[stampCount++] = seconds;
                    }
                }
                else if (stampCount == 0 && TrySplitTag(inner, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value))
                {
                    isTag = true;
                    if (key.Equals("ti", StringComparison.OrdinalIgnoreCase)) { title = value.Trim().ToString(); }
                    else if (key.Equals("ar", StringComparison.OrdinalIgnoreCase)) { artist = value.Trim().ToString(); }
                    else if (key.Equals("al", StringComparison.OrdinalIgnoreCase)) { album = value.Trim().ToString(); }
                    else if (key.Equals("offset", StringComparison.OrdinalIgnoreCase) &&
                             int.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int ms))
                    {
                        offsetSeconds = ms / 1000.0;
                    }
                }
                else
                {
                    break; // corchete que forma parte del texto
                }

                line = line[(close + 1)..].TrimStart(); // "[00:01.00] [00:05.00]texto" son dos marcas
            }

            string content = StripWordTimestamps(line.Trim());
            if (stampCount > 0)
            {
                for (int i = 0; i < stampCount; i++)
                {
                    synced.Add(new LyricsLine(stamps[i], content));
                }
            }
            else if (!isTag)
            {
                plain.Add(new LyricsLine(0, content));
            }
        }

        if (synced.Count == 0)
        {
            return new LyricsDocument(plain, false) { Title = title, Artist = artist, Album = album };
        }

        // Offset positivo = la letra aparece antes.
        for (int i = 0; i < synced.Count; i++)
        {
            synced[i] = synced[i] with { TimeSeconds = Math.Max(0, synced[i].TimeSeconds - offsetSeconds) };
        }

        // Orden estable por tiempo (List.Sort no es estable): se ordena por (tiempo, índice original).
        var indexed = new (double Time, int Index, LyricsLine Line)[synced.Count];
        for (int i = 0; i < synced.Count; i++)
        {
            indexed[i] = (synced[i].TimeSeconds, i, synced[i]);
        }

        Array.Sort(indexed, static (a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Index.CompareTo(b.Index));
        var ordered = new LyricsLine[indexed.Length];
        for (int i = 0; i < indexed.Length; i++)
        {
            ordered[i] = indexed[i].Line;
        }

        return new LyricsDocument(ordered, true) { Title = title, Artist = artist, Album = album };
    }

    /// <summary>Texto LRC (UTF-8 sin BOM al guardarlo). Las letras sin sincronizar se guardan como texto plano.</summary>
    public static string Serialize(LyricsDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sb = new StringBuilder(document.Lines.Count * 40 + 64);
        AppendTag(sb, "ti", document.Title);
        AppendTag(sb, "ar", document.Artist);
        AppendTag(sb, "al", document.Album);
        if (document.IsSynchronized)
        {
            sb.Append("[by:Monshou No Music]\n");
        }

        foreach (LyricsLine line in document.Lines)
        {
            string text = line.Text.Replace('\n', ' ').Replace('\r', ' ');
            if (document.IsSynchronized)
            {
                AppendTimestamp(sb, line.TimeSeconds);
            }

            sb.Append(text).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Decodifica bytes de un .lrc: BOM UTF-8/UTF-16, UTF-8 válido o Latin-1 como último recurso.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        return System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    /// <summary>mm:ss, mm:ss.x, mm:ss.xx, mm:ss.xxx o mm:ss:xx (minutos de cualquier longitud).</summary>
    public static bool TryParseTimestamp(ReadOnlySpan<char> s, out double seconds)
    {
        seconds = 0;
        int colon = s.IndexOf(':');
        if (colon <= 0 || colon > 4)
        {
            return false;
        }

        if (!int.TryParse(s[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
        {
            return false;
        }

        ReadOnlySpan<char> rest = s[(colon + 1)..];
        int sep = rest.IndexOfAny('.', ':');
        ReadOnlySpan<char> secPart = sep >= 0 ? rest[..sep] : rest;
        if (secPart.Length is 0 or > 2 || !int.TryParse(secPart, NumberStyles.None, CultureInfo.InvariantCulture, out int secs) || secs > 59)
        {
            return false;
        }

        double fraction = 0;
        if (sep >= 0)
        {
            ReadOnlySpan<char> frac = rest[(sep + 1)..];
            if (frac.Length is 0 or > 3 || !int.TryParse(frac, NumberStyles.None, CultureInfo.InvariantCulture, out int f))
            {
                return false;
            }

            fraction = f / Math.Pow(10, frac.Length);
        }

        seconds = (minutes * 60) + secs + fraction;
        return true;
    }

    /// <summary>
    /// Etiquetas de cabecera conocidas. El resto de corchetes con dos puntos es letra: "[Coro: todos]".
    /// </summary>
    private static bool IsHeaderTag(ReadOnlySpan<char> key)
    {
        Span<char> lower = stackalloc char[10];
        int n = key.ToLowerInvariant(lower);
        return n > 0 && lower[..n] is "ti" or "ar" or "al" or "au" or "lr" or "by" or "re" or "ve" or "la" or "id" or "tool" or "offset" or "length" or "encoding";
    }

    private static bool TrySplitTag(ReadOnlySpan<char> inner, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value)
    {
        int colon = inner.IndexOf(':');
        key = default;
        value = default;
        if (colon <= 0 || colon > 10)
        {
            return false;
        }

        key = inner[..colon].Trim();
        if (!IsHeaderTag(key))
        {
            return false;
        }

        value = inner[(colon + 1)..];
        return true;
    }

    private static string StripWordTimestamps(ReadOnlySpan<char> text)
    {
        if (text.IndexOf('<') < 0)
        {
            return text.ToString();
        }

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '<')
            {
                // Una marca <mmmm:ss.xxx> es corta: sin este tope, muchos '<' seguidos costaban tiempo cuadrático.
                int close = text.Slice(i, Math.Min(MaxStampLength, text.Length - i)).IndexOf('>');
                if (close > 0 && TryParseTimestamp(text.Slice(i + 1, close - 1), out _))
                {
                    i += close + 1;
                    continue;
                }
            }

            sb.Append(text[i]);
            i++;
        }

        return sb.ToString().Trim();
    }

    private static void AppendTag(StringBuilder sb, string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            sb.Append('[').Append(key).Append(':').Append(value.Replace(']', ')').Replace('\n', ' ')).Append("]\n");
        }
    }

    private static void AppendTimestamp(StringBuilder sb, double seconds)
    {
        long centis = (long)Math.Round(Math.Max(0, seconds) * 100);
        long minutes = centis / 6000;
        long secs = centis / 100 % 60;
        long cs = centis % 100;
        sb.Append('[')
          .Append(minutes.ToString("00", CultureInfo.InvariantCulture)).Append(':')
          .Append(secs.ToString("00", CultureInfo.InvariantCulture)).Append('.')
          .Append(cs.ToString("00", CultureInfo.InvariantCulture)).Append(']');
    }
}
