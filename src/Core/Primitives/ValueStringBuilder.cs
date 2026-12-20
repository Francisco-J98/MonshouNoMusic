using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Core.Primitives;

/// <summary>
/// Constructor de texto <c>ref struct</c> sin asignaciones en el heap mientras el contenido quepa
/// en el buffer inicial (normalmente <c>stackalloc</c>). Si crece, alquila de
/// <see cref="ArrayPool{T}.Shared"/> y lo devuelve en <see cref="Dispose"/>.
/// </summary>
/// <example>
/// <code>
/// var sb = new ValueStringBuilder(stackalloc char[128]);
/// sb.Append("Pista ");
/// sb.Append(trackNumber);
/// ReadOnlySpan&lt;char&gt; text = sb.AsSpan();
/// sb.Dispose();
/// </code>
/// </example>
public ref struct ValueStringBuilder
{
    private char[]? _rented;
    private Span<char> _chars;
    private int _length;

    /// <summary>Crea el builder sobre un buffer proporcionado por el llamador.</summary>
    public ValueStringBuilder(Span<char> initialBuffer)
    {
        _rented = null;
        _chars = initialBuffer;
        _length = 0;
    }

    /// <summary>Crea el builder alquilando un buffer del <see cref="ArrayPool{T}"/>.</summary>
    public ValueStringBuilder(int initialCapacity)
    {
        _rented = ArrayPool<char>.Shared.Rent(Math.Max(initialCapacity, 16));
        _chars = _rented;
        _length = 0;
    }

    /// <summary>Longitud actual del contenido.</summary>
    public int Length
    {
        readonly get => _length;
        set
        {
            Debug.Assert(value >= 0 && value <= _chars.Length);
            _length = value;
        }
    }

    /// <summary>Capacidad del buffer actual.</summary>
    public readonly int Capacity => _chars.Length;

    /// <summary>Acceso por referencia a un carácter.</summary>
    public ref char this[int index]
    {
        get
        {
            Debug.Assert((uint)index < (uint)_length);
            return ref _chars[index];
        }
    }

    /// <summary>Vista del contenido actual (válida hasta la próxima mutación o Dispose).</summary>
    public readonly ReadOnlySpan<char> AsSpan() => _chars[.._length];

    /// <summary>Vista desde <paramref name="start"/>.</summary>
    public readonly ReadOnlySpan<char> AsSpan(int start) => _chars[start.._length];

    /// <summary>Vista parcial.</summary>
    public readonly ReadOnlySpan<char> AsSpan(int start, int length) => _chars.Slice(start, length);

    /// <summary>Vacía el contenido conservando el buffer.</summary>
    public void Clear() => _length = 0;

    /// <summary>Asegura capacidad para <paramref name="capacity"/> caracteres.</summary>
    public void EnsureCapacity(int capacity)
    {
        if ((uint)capacity > (uint)_chars.Length)
        {
            Grow(capacity - _length);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(char c)
    {
        int pos = _length;
        Span<char> chars = _chars;
        if ((uint)pos < (uint)chars.Length)
        {
            chars[pos] = c;
            _length = pos + 1;
        }
        else
        {
            GrowAndAppend(c);
        }
    }

    public void Append(char c, int count)
    {
        if (count <= 0)
        {
            return;
        }

        if (_length > _chars.Length - count)
        {
            Grow(count);
        }

        _chars.Slice(_length, count).Fill(c);
        _length += count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(scoped ReadOnlySpan<char> value)
    {
        if (value.Length == 1)
        {
            Append(value[0]);
            return;
        }

        if (_length > _chars.Length - value.Length)
        {
            Grow(value.Length);
        }

        value.CopyTo(_chars[_length..]);
        _length += value.Length;
    }

    public void Append(string? value)
    {
        if (value is not null)
        {
            Append(value.AsSpan());
        }
    }

    public void Append(int value, scoped ReadOnlySpan<char> format = default) => AppendSpanFormattable(value, format);

    public void Append(long value, scoped ReadOnlySpan<char> format = default) => AppendSpanFormattable(value, format);

    public void Append(uint value, scoped ReadOnlySpan<char> format = default) => AppendSpanFormattable(value, format);

    public void Append(ulong value, scoped ReadOnlySpan<char> format = default) => AppendSpanFormattable(value, format);

    public void Append(float value, scoped ReadOnlySpan<char> format = default) => AppendSpanFormattable(value, format);

    public void Append(double value, scoped ReadOnlySpan<char> format = default) => AppendSpanFormattable(value, format);

    public void Append(bool value) => Append(value ? "true" : "false");

    /// <summary>
    /// Añade cualquier <see cref="ISpanFormattable"/> sin boxing (la restricción genérica permite al
    /// JIT especializar la llamada para tipos valor). Usa <see cref="CultureInfo.InvariantCulture"/>.
    /// </summary>
    public void AppendSpanFormattable<T>(T value, scoped ReadOnlySpan<char> format = default)
        where T : ISpanFormattable
    {
        int charsWritten;
        while (!value.TryFormat(_chars[_length..], out charsWritten, format, CultureInfo.InvariantCulture))
        {
            Grow(Math.Max(16, _chars.Length - _length + 1));
        }

        _length += charsWritten;
    }

    /// <summary>Inserta texto en <paramref name="index"/> desplazando el resto.</summary>
    public void Insert(int index, scoped ReadOnlySpan<char> value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)_length, nameof(index));
        if (_length > _chars.Length - value.Length)
        {
            Grow(value.Length);
        }

        int remaining = _length - index;
        _chars.Slice(index, remaining).CopyTo(_chars[(index + value.Length)..]);
        value.CopyTo(_chars[index..]);
        _length += value.Length;
    }

    /// <summary>Reserva <paramref name="length"/> caracteres y devuelve el hueco para escribir directamente.</summary>
    public Span<char> AppendSpan(int length)
    {
        int origPos = _length;
        if (origPos > _chars.Length - length)
        {
            Grow(length);
        }

        _length = origPos + length;
        return _chars.Slice(origPos, length);
    }

    /// <summary>Copia el contenido al destino sin asignar.</summary>
    public readonly bool TryCopyTo(Span<char> destination, out int charsWritten)
    {
        if (_chars[.._length].TryCopyTo(destination))
        {
            charsWritten = _length;
            return true;
        }

        charsWritten = 0;
        return false;
    }

    /// <summary>
    /// Materializa un <see cref="string"/> (ÚNICA operación que asigna) y libera el buffer alquilado.
    /// No usar en hot-paths: preferir <see cref="AsSpan()"/> o cachés de strings.
    /// </summary>
    public override string ToString()
    {
        string s = _chars[.._length].ToString();
        Dispose();
        return s;
    }

    /// <summary>Devuelve el buffer alquilado al pool (si existe).</summary>
    public void Dispose()
    {
        char[]? toReturn = _rented;
        this = default;
        if (toReturn is not null)
        {
            ArrayPool<char>.Shared.Return(toReturn);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowAndAppend(char c)
    {
        Grow(1);
        Append(c);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additionalCapacityBeyondPos)
    {
        Debug.Assert(additionalCapacityBeyondPos > 0);
        const uint ArrayMaxLength = 0x7FFFFFC7;
        int newCapacity = (int)Math.Max(
            (uint)(_length + additionalCapacityBeyondPos),
            Math.Min((uint)_chars.Length * 2, ArrayMaxLength));

        char[] poolArray = ArrayPool<char>.Shared.Rent(newCapacity);
        _chars[.._length].CopyTo(poolArray);

        char[]? toReturn = _rented;
        _chars = _rented = poolArray;
        if (toReturn is not null)
        {
            ArrayPool<char>.Shared.Return(toReturn);
        }
    }
}
