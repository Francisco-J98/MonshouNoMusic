using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Core.Primitives;

/// <summary>
/// Almacenamiento inline de 256 caracteres (C# 12 <see cref="InlineArrayAttribute"/>):
/// permite guardar texto dentro de structs sin referencias al heap.
/// </summary>
[InlineArray(Capacity)]
public struct FixedChars256
{
    /// <summary>Capacidad en caracteres.</summary>
    public const int Capacity = 256;

    private char _element0;
}

/// <summary>
/// Texto de longitud acotada almacenado por valor (sin heap). Trunca silenciosamente lo que exceda
/// <see cref="FixedChars256.Capacity"/>. Usado por el logger para copiar mensajes a su cola.
/// </summary>
public struct FixedText256
{
    private FixedChars256 _chars;
    private int _length;

    /// <summary>Longitud actual.</summary>
    public readonly int Length => _length;

    /// <summary>Indica si se truncó contenido en la última asignación.</summary>
    public bool WasTruncated { readonly get; private set; }

    /// <summary>Sustituye el contenido (copia, sin asignar).</summary>
    public void Set(scoped ReadOnlySpan<char> value)
    {
        int count = Math.Min(value.Length, FixedChars256.Capacity);
        value[..count].CopyTo(_chars);
        _length = count;
        WasTruncated = count < value.Length;
    }

    /// <summary>Vista de solo lectura del contenido.</summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<char> AsSpan() => ((ReadOnlySpan<char>)_chars)[.._length];
}
