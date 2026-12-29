using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MonshouNoMusic.Utils.Hashing;

/// <summary>
/// Hash FNV-1a de 64 bits: estable entre ejecuciones y plataformas (a diferencia de
/// <see cref="string.GetHashCode()"/>). Usado para claves de carátulas y de rutas.
/// </summary>
public static class Fnv1a64
{
    public const ulong OffsetBasis = 14695981039346656037UL;
    public const ulong Prime = 1099511628211UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Hash(ReadOnlySpan<byte> data, ulong seed = OffsetBasis)
    {
        ulong hash = seed;
        foreach (byte b in data)
        {
            hash ^= b;
            hash *= Prime;
        }

        return hash == 0 ? 1 : hash; // 0 se reserva como "sin valor".
    }

    /// <summary>Hash de texto UTF-16 (bytes en little-endian).</summary>
    public static ulong Hash(ReadOnlySpan<char> text, ulong seed = OffsetBasis) => Hash(MemoryMarshal.AsBytes(text), seed);

    /// <summary>
    /// Hash de ruta insensible a mayúsculas (para Windows/macOS) sin asignar: pliega ASCII a minúsculas.
    /// </summary>
    public static ulong HashPathIgnoreCase(ReadOnlySpan<char> path)
    {
        ulong hash = OffsetBasis;
        foreach (char raw in path)
        {
            char c = raw is >= 'A' and <= 'Z' ? (char)(raw | 0x20) : raw == '\\' ? '/' : raw;
            hash ^= (byte)c;
            hash *= Prime;
            hash ^= (byte)(c >> 8);
            hash *= Prime;
        }

        return hash == 0 ? 1 : hash;
    }

    /// <summary>Combina incrementalmente (p. ej. tamaño + mtime + ruta).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Combine(ulong hash, long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        MemoryMarshal.Write(bytes, in value);
        return Hash(bytes, hash);
    }

    /// <summary>
    /// Clave de carátula de un fichero: ruta (sin mayúsculas) + mtime. Cualquier reescritura del
    /// fichero (edición de tags/carátula) cambia la clave, de modo que las miniaturas en caché de
    /// la versión anterior nunca se reutilizan. Nunca devuelve 0 (reservado para "sin carátula").
    /// </summary>
    public static ulong ArtworkKeyForFile(ReadOnlySpan<char> path, long modifiedUtcTicks) =>
        Combine(HashPathIgnoreCase(path), modifiedUtcTicks) | 1UL;
}
