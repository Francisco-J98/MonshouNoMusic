using System;
using System.Buffers;

namespace MonshouNoMusic.Utils.Memory;

/// <summary>
/// Buffer alquilado de <see cref="ArrayPool{T}.Shared"/> con longitud lógica exacta. Usar con
/// <c>using</c>: <see cref="Dispose"/> lo devuelve al pool. Struct: no asigna al crearse.
/// </summary>
public struct PooledBuffer<T> : IDisposable
{
    private T[]? _array;

    public PooledBuffer(int length, bool clear = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        _array = length == 0 ? [] : ArrayPool<T>.Shared.Rent(length);
        Length = length;
        if (clear && length > 0)
        {
            System.Array.Clear(_array, 0, length);
        }
    }

    public int Length { get; }

    public readonly Span<T> Span => _array is null ? default : _array.AsSpan(0, Length);

    public readonly Memory<T> Memory => _array is null ? default : _array.AsMemory(0, Length);

    /// <summary>Array subyacente (puede ser más largo que <see cref="Length"/>).</summary>
    public readonly T[] Array => _array ?? [];

    public void Dispose()
    {
        T[]? array = _array;
        _array = null;
        if (array is { Length: > 0 })
        {
            ArrayPool<T>.Shared.Return(array, clearArray: System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }
}
