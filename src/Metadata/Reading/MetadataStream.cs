using System;
using System.IO;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>Utilidades de lectura acotada sobre <see cref="Stream"/> (nunca leen más allá del fichero).</summary>
internal static class MetadataStream
{
    /// <summary>Tamaño máximo de un bloque de texto (letras incluidas) que se carga en memoria.</summary>
    public const int MaxTextPayload = 1 << 20;

    /// <summary>Tamaño máximo de una carátula embebida aceptada.</summary>
    public const int MaxPicturePayload = 32 << 20;

    public static bool ReadExactly(Stream stream, Span<byte> destination) =>
        stream.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false) == destination.Length;

    /// <summary>Avanza <paramref name="count"/> bytes; devuelve <c>false</c> si se sale del fichero.</summary>
    public static bool Skip(Stream stream, long count)
    {
        if (count < 0)
        {
            return false;
        }

        long target = stream.Position + count;
        if (target > stream.Length)
        {
            return false;
        }

        stream.Position = target;
        return true;
    }

    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.None);
}
