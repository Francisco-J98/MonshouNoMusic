using System;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Core.Primitives;

/// <summary>
/// Pool de objetos de un solo hilo (pensado para el hilo principal de Godot: filas de listas
/// virtualizadas, nodos de UI reutilizables, objetos de comando).
/// <para>
/// <see cref="Rent"/> y <see cref="Return"/> no asignan mientras haya objetos en el pool; solo el
/// <c>factory</c> crea instancias nuevas cuando el pool está vacío. El delegado se captura una sola
/// vez en el constructor (no es un hot-path).
/// </para>
/// </summary>
/// <typeparam name="T">Tipo de referencia reutilizable.</typeparam>
public sealed class ObjectPool<T> where T : class
{
    private readonly Func<T> _factory;
    private readonly Action<T>? _onDestroy;
    private readonly T?[] _items;
    private int _count;
    private int _totalCreated;

    /// <param name="factory">Crea una instancia nueva cuando el pool está vacío.</param>
    /// <param name="maxRetained">Máximo de instancias retenidas; el exceso se destruye.</param>
    /// <param name="onDestroy">Opcional: libera recursos de instancias descartadas (p. ej. <c>QueueFree</c>).</param>
    public ObjectPool(Func<T> factory, int maxRetained = 64, Action<T>? onDestroy = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetained, 1);
        _factory = factory;
        _onDestroy = onDestroy;
        _items = new T?[maxRetained];
    }

    /// <summary>Instancias disponibles en el pool.</summary>
    public int AvailableCount => _count;

    /// <summary>Total de instancias creadas por el factory durante la vida del pool.</summary>
    public int TotalCreated => _totalCreated;

    /// <summary>Capacidad máxima retenida.</summary>
    public int MaxRetained => _items.Length;

    /// <summary>Pre-crea instancias para evitar asignaciones posteriores.</summary>
    public void Prewarm(int count)
    {
        int target = Math.Min(count, _items.Length);
        while (_count < target)
        {
            _items[_count++] = Create();
        }
    }

    /// <summary>Obtiene una instancia del pool o crea una nueva.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Rent()
    {
        T item;
        if (_count > 0)
        {
            int index = --_count;
            item = _items[index]!;
            _items[index] = null;
        }
        else
        {
            item = Create();
        }

        if (item is IPoolable poolable)
        {
            poolable.OnRent();
        }

        return item;
    }

    /// <summary>Obtiene una instancia envuelta en un handle <c>using</c>.</summary>
    public PooledObject<T> RentScoped() => new(this, Rent());

    /// <summary>Devuelve una instancia al pool.</summary>
    public void Return(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item is IPoolable poolable)
        {
            poolable.OnReturn();
        }

        if (_count < _items.Length)
        {
            _items[_count++] = item;
        }
        else
        {
            _onDestroy?.Invoke(item);
        }
    }

    /// <summary>Destruye todas las instancias retenidas.</summary>
    public void Clear()
    {
        for (int i = 0; i < _count; i++)
        {
            T item = _items[i]!;
            _items[i] = null;
            _onDestroy?.Invoke(item);
        }

        _count = 0;
    }

    private T Create()
    {
        _totalCreated++;
        return _factory() ?? throw new InvalidOperationException("El factory del pool devolvió null.");
    }
}

/// <summary>Handle <c>using</c> sin asignaciones que devuelve el objeto al pool al hacer Dispose.</summary>
public readonly struct PooledObject<T> : IDisposable where T : class
{
    private readonly ObjectPool<T>? _pool;

    internal PooledObject(ObjectPool<T> pool, T value)
    {
        _pool = pool;
        Value = value;
    }

    /// <summary>Objeto alquilado.</summary>
    public T Value { get; }

    public void Dispose() => _pool?.Return(Value);
}
