using System;
using System.IO;

namespace MonshouNoMusic.Utils.IO;

/// <summary>Utilidades de rutas multiplataforma sin asignaciones.</summary>
public static class PathUtils
{
    /// <summary>Comparación de rutas acorde al sistema de ficheros del SO.</summary>
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Indica si <paramref name="path"/> está dentro de <paramref name="root"/> (o es igual).</summary>
    /// <remarks>
    /// Las rutas con segmentos <c>..</c> o <c>.</c> se normalizan antes de comparar, de modo que
    /// <c>/music/../etc/passwd</c> no se considera dentro de <c>/music</c> (defensa contra path traversal).
    /// </remarks>
    public static bool IsUnderRoot(ReadOnlySpan<char> root, ReadOnlySpan<char> path)
    {
        if (HasDotSegment(root) || HasDotSegment(path))
        {
            try
            {
                return IsUnderRoot(Path.GetFullPath(root.ToString()), Path.GetFullPath(path.ToString()));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        root = Path.TrimEndingDirectorySeparator(root);
        if (!path.StartsWith(root, PathComparison))
        {
            return false;
        }

        if (path.Length == root.Length)
        {
            return true;
        }

        char next = path[root.Length];
        return next == Path.DirectorySeparatorChar || next == Path.AltDirectorySeparatorChar;
    }

    /// <summary>Indica si la ruta contiene un segmento <c>.</c> o <c>..</c> (con cualquier separador).</summary>
    public static bool HasDotSegment(ReadOnlySpan<char> path)
    {
        int start = 0;
        for (int i = 0; i <= path.Length; i++)
        {
            if (i == path.Length || path[i] == '/' || path[i] == '\\')
            {
                ReadOnlySpan<char> segment = path[start..i];
                if (segment is "." or "..")
                {
                    return true;
                }

                start = i + 1;
            }
        }

        return false;
    }

    /// <summary>Normaliza separadores al del SO en un destino. Devuelve caracteres escritos.</summary>
    public static int NormalizeSeparators(ReadOnlySpan<char> path, Span<char> destination)
    {
        int count = Math.Min(path.Length, destination.Length);
        for (int i = 0; i < count; i++)
        {
            char c = path[i];
            destination[i] = c == '/' || c == '\\' ? Path.DirectorySeparatorChar : c;
        }

        return count;
    }

    /// <summary>
    /// Ruta relativa de <paramref name="path"/> respecto a <paramref name="baseDirectory"/>, si
    /// comparte raíz (para exportar <c>.m3u8</c> portables). Asigna: no es hot-path.
    /// </summary>
    public static string GetRelativeOrAbsolute(string baseDirectory, string path)
    {
        string relative = Path.GetRelativePath(baseDirectory, path);
        return Path.IsPathRooted(relative) ? path : relative.Replace('\\', '/');
    }

    /// <summary>
    /// Devuelve una ruta libre añadiendo " (n)" si <paramref name="desiredPath"/> ya existe.
    /// </summary>
    public static string GetAvailablePath(string desiredPath, int maxAttempts = 999)
    {
        if (!File.Exists(desiredPath) && !Directory.Exists(desiredPath))
        {
            return desiredPath;
        }

        string directory = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(desiredPath);
        string extension = Path.GetExtension(desiredPath);
        for (int i = 2; i <= maxAttempts; i++)
        {
            string candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"No hay nombre libre para '{desiredPath}'.");
    }
}
