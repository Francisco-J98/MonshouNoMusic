using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace MonshouNoMusic.Core.Primitives;

/// <summary>
/// Buffer circular lock-free <b>SPSC</b> (un productor / un consumidor) de capacidad potencia de dos.
/// <para>
/// Diseñado para el pipeline de audio: el hilo decodificador escribe muestras PCM y el hilo de
/// audio (o <c>_Process</c>) las consume. Ninguna operación de lectura/escritura asigna memoria.
/// </para>
/// <para>
/// Reglas de concurrencia: <see cref="Write"/> solo desde el hilo productor, <see cref="Read"/>/
/// <see cref="Peek"/>/<see cref="Skip"/> solo desde el hilo consumidor. <see cref="Clear"/> requiere
/// que ambos hilos estén detenidos (p. ej. durante un seek con el decodificador pausado).
/// </para>
/// </summary>
/// <typeparam name="T">Tipo de elemento (normalmente <see cref="float"/> para PCM entrelazado).</typeparam>
public sealed class RingBuffer<T>
{
    private readonly T[] _buffer;
    private readonly int _mask;
    private RingBufferCursors _cursors;

    /// <summary>Crea un buffer con capacidad redondeada a la siguiente potencia de dos.</summary>
    /// <param name="minimumCapacity">Capacidad mínima solicitada (≥ 2).</param>
    public RingBuffer(int minimumCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumCapacity, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimumCapacity, 1 << 30);
        int capacity = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)minimumCapacity);
        _buffer = new T[capacity];
        _mask = capacity - 1;
    }

    /// <summary>Capacidad total en elementos.</summary>
    public int Capacity => _buffer.Length;

    /// <summary>Elementos disponibles para leer (instantánea coherente desde el consumidor).</summary>
    public int AvailableToRead
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (int)(Volatile.Read(ref _cursors.Write) - Volatile.Read(ref _cursors.Read));
    }

    /// <summary>Espacio libre para escribir (instantánea coherente desde el productor).</summary>
    public int AvailableToWrite
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _buffer.Length - AvailableToRead;
    }

    /// <summary>Indica si no hay elementos para leer.</summary>
    public bool IsEmpty => AvailableToRead == 0;

    /// <summary>
    /// Escribe tantos elementos de <paramref name="source"/> como quepan. Solo hilo productor.
    /// </summary>
    /// <returns>Número de elementos realmente escritos.</returns>
    public int Write(ReadOnlySpan<T> source)
    {
        long write = _cursors.Write; // solo el productor modifica Write
        long read = Volatile.Read(ref _cursors.Read);
        int free = _buffer.Length - (int)(write - read);
        int count = Math.Min(free, source.Length);
        if (count <= 0)
        {
            return 0;
        }

        int start = (int)(write & _mask);
        int firstChunk = Math.Min(count, _buffer.Length - start);
        source[..firstChunk].CopyTo(_buffer.AsSpan(start, firstChunk));
        if (count > firstChunk)
        {
            source.Slice(firstChunk, count - firstChunk).CopyTo(_buffer.AsSpan(0, count - firstChunk));
        }

        Volatile.Write(ref _cursors.Write, write + count);
        return count;
    }

    /// <summary>Escribe un único elemento. Solo hilo productor.</summary>
    public bool TryWrite(T item)
    {
        long write = _cursors.Write;
        long read = Volatile.Read(ref _cursors.Read);
        if (write - read >= _buffer.Length)
        {
            return false;
        }

        _buffer[(int)(write & _mask)] = item;
        Volatile.Write(ref _cursors.Write, write + 1);
        return true;
    }

    /// <summary>Lee y consume hasta <c>destination.Length</c> elementos. Solo hilo consumidor.</summary>
    /// <returns>Número de elementos leídos.</returns>
    public int Read(Span<T> destination)
    {
        int count = CopyOut(destination, out long read);
        if (count > 0)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                ClearRange(read, count);
            }

            Volatile.Write(ref _cursors.Read, read + count);
        }

        return count;
    }

    /// <summary>Lee un único elemento. Solo hilo consumidor.</summary>
    public bool TryRead(out T item)
    {
        long read = _cursors.Read;
        long write = Volatile.Read(ref _cursors.Write);
        if (write == read)
        {
            item = default!;
            return false;
        }

        int index = (int)(read & _mask);
        item = _buffer[index];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _buffer[index] = default!;
        }

        Volatile.Write(ref _cursors.Read, read + 1);
        return true;
    }

    /// <summary>Copia sin consumir hasta <c>destination.Length</c> elementos. Solo hilo consumidor.</summary>
    public int Peek(Span<T> destination) => CopyOut(destination, out _);

    /// <summary>Descarta hasta <paramref name="count"/> elementos. Solo hilo consumidor.</summary>
    /// <returns>Elementos descartados.</returns>
    public int Skip(int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        long read = _cursors.Read;
        long write = Volatile.Read(ref _cursors.Write);
        int skipped = Math.Min(count, (int)(write - read));
        if (skipped > 0)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                ClearRange(read, skipped);
            }

            Volatile.Write(ref _cursors.Read, read + skipped);
        }

        return skipped;
    }

    /// <summary>
    /// Vacía el buffer. <b>Solo</b> debe llamarse cuando productor y consumidor están detenidos.
    /// </summary>
    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(_buffer);
        }

        Volatile.Write(ref _cursors.Read, 0);
        Volatile.Write(ref _cursors.Write, 0);
    }

    private int CopyOut(Span<T> destination, out long read)
    {
        read = _cursors.Read; // solo el consumidor modifica Read
        long write = Volatile.Read(ref _cursors.Write);
        int count = Math.Min((int)(write - read), destination.Length);
        if (count <= 0)
        {
            return 0;
        }

        int start = (int)(read & _mask);
        int firstChunk = Math.Min(count, _buffer.Length - start);
        _buffer.AsSpan(start, firstChunk).CopyTo(destination);
        if (count > firstChunk)
        {
            _buffer.AsSpan(0, count - firstChunk).CopyTo(destination[firstChunk..]);
        }

        return count;
    }

    private void ClearRange(long from, int count)
    {
        int start = (int)(from & _mask);
        int firstChunk = Math.Min(count, _buffer.Length - start);
        _buffer.AsSpan(start, firstChunk).Clear();
        if (count > firstChunk)
        {
            _buffer.AsSpan(0, count - firstChunk).Clear();
        }
    }
}

/// <summary>
/// Cursores separados por 64 bytes (línea de caché) para evitar <i>false sharing</i> entre el hilo
/// productor y el consumidor. Declarado fuera de <see cref="RingBuffer{T}"/> porque el CLR no
/// permite <c>LayoutKind.Explicit</c> en tipos genéricos (un struct anidado en una clase genérica lo es).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 192)]
internal struct RingBufferCursors
{
    [FieldOffset(64)] public long Read;
    [FieldOffset(128)] public long Write;
}
