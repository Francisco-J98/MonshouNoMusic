using System;
using System.Collections.Generic;

namespace MonshouNoMusic.Utils.IO;

/// <summary>
/// Elige las carpetas que hay que vigilar a partir de las rutas de audio que conoce el sistema (en Android,
/// el índice de MediaStore). Puro y testeable.
/// <para>
/// Para cada volumen (memoria interna, SD, USB) se toma la carpeta de primer nivel que contiene cada audio:
/// <c>/storage/emulated/0/Download/x/y.mp3</c> → <c>/storage/emulated/0/Download</c>. Así se encuentra la
/// música esté donde esté (Music, Download, carpetas propias, la SD…) sin recorrer todo el almacenamiento,
/// y una sola carpeta recursiva cubre todos sus subdirectorios. Los audios sueltos en la raíz del volumen
/// hacen que se vigile la raíz entera (se descarta entonces el resto de carpetas de ese volumen).
/// Se ignoran <c>Android/</c> (datos privados de apps), carpetas ocultas y rutas fuera de los volúmenes.
/// </para>
/// </summary>
public static class MusicDirectoryDiscovery
{
    public static IReadOnlyList<string> TopLevelDirectories(IReadOnlyList<string> volumeRoots, IEnumerable<string> audioPaths)
    {
        ArgumentNullException.ThrowIfNull(volumeRoots);
        ArgumentNullException.ThrowIfNull(audioPaths);

        var perRoot = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var wholeRoot = new HashSet<string>(StringComparer.Ordinal);
        var roots = new List<string>(volumeRoots.Count);
        foreach (string r in volumeRoots)
        {
            if (!string.IsNullOrWhiteSpace(r))
            {
                roots.Add(r.TrimEnd('/'));
            }
        }

        // Raíces más largas primero (un volumen montado dentro de otro).
        roots.Sort(static (a, b) => b.Length.CompareTo(a.Length));

        foreach (string path in audioPaths)
        {
            if (string.IsNullOrEmpty(path) || path.Contains("/../", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string root in roots)
            {
                if (path.Length <= root.Length + 1 || !path.StartsWith(root, StringComparison.Ordinal) || path[root.Length] != '/')
                {
                    continue;
                }

                ReadOnlySpan<char> rest = path.AsSpan(root.Length + 1);
                int slash = rest.IndexOf('/');
                if (slash < 0)
                {
                    wholeRoot.Add(root); // audio suelto en la raíz del volumen
                }
                else if (slash > 0)
                {
                    ReadOnlySpan<char> first = rest[..slash];
                    if (first[0] != '.' && !first.Equals("Android", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!perRoot.TryGetValue(root, out SortedSet<string>? set))
                        {
                            set = new SortedSet<string>(StringComparer.Ordinal);
                            perRoot[root] = set;
                        }

                        set.Add(string.Concat(root, "/", first));
                    }
                }

                break;
            }
        }

        var result = new List<string>();
        foreach (string root in roots)
        {
            if (wholeRoot.Contains(root))
            {
                result.Add(root);
            }
            else if (perRoot.TryGetValue(root, out SortedSet<string>? set))
            {
                result.AddRange(set);
            }
        }

        return result;
    }
}
