using System;
using System.IO;

namespace MonshouNoMusic.Utils.IO;

/// <summary>
/// Carátula de carpeta: la imagen <c>cover</c>, <c>folder</c>, <c>front</c>, <c>album</c> o <c>albumart</c>
/// (<c>.jpg</c>, <c>.jpeg</c>, <c>.png</c> o <c>.webp</c>) que acompaña a las pistas sin carátula embebida.
/// La lista de nombres es única para el escáner (que decide si la pista tiene carátula) y para el lector
/// (que la carga).
/// </summary>
public static class FolderArtwork
{
    private static readonly string[] s_names = ["cover", "folder", "front", "album", "albumart"];
    private static readonly string[] s_extensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>Nombres de archivo admitidos, sin extensión, por orden de preferencia.</summary>
    public static ReadOnlySpan<string> Names => s_names;

    /// <summary>Extensiones admitidas, por orden de preferencia.</summary>
    public static ReadOnlySpan<string> Extensions => s_extensions;

    /// <summary>
    /// Indica si la carpeta contiene alguna imagen de carátula. Nunca lanza: una carpeta ilegible cuenta
    /// como «sin carátula».
    /// </summary>
    public static bool ExistsIn(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        try
        {
            foreach (string name in s_names)
            {
                foreach (string extension in s_extensions)
                {
                    if (File.Exists(Path.Join(directory, name + extension)))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex) || ex is ArgumentException or NotSupportedException)
        {
            return false;
        }

        return false;
    }
}
