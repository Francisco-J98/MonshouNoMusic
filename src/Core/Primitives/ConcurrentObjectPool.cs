using System;
using System.Threading;

namespace MonshouNoMusic.Core.Primitives;

/// <summary>
/// Variante segura para múltiples hilos de <see cref="ObjectPool{T}"/>
/// (escáner multihilo, workers de decodificación). Usa <see cref="Lock"/> (.NET 9+),
/// cuya adquisición no asigna memoria.
/// </summary>
public sealed class ConcurrentObjectPool<T> where T : class
{
    private readonly Func<T> _factory;
    private readonly T?[] _items;
    private readonly Lock _gate = new();
    private int _count;

    public ConcurrentObjectPool(Func<T> factory, int maxRetained = 64)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetained, 1);
        _factory = factory;
        _items = new T?[maxRetained];
    }

    public int AvailableCount
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public T Rent()
    {
        T? item = null;
        lock (_gate)
        {
            if (_count > 0)
            {
                int index = --_count;
                item = _items[index];
                _items[index] = null;
            }
        }

        item ??= _factory() ?? throw new InvalidOperationException("El factory del pool devolvió null.");
        if (item is IPoolable poolable)
        {
            poolable.OnRent();
        }

        return item;
    }

    public void Return(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item is IPoolable poolable)
        {
            poolable.OnReturn();
        }

        lock (_gate)
        {
            if (_count < _items.Length)
            {
                _items[_count++] = item;
            }
        }
    }
}
