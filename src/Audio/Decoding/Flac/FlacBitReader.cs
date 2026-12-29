using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Audio.Decoding.Flac;

/// <summary>
/// Lector de bits big-endian sobre un buffer contiguo (una trama FLAC completa). Mantiene una
/// ventana de 64 bits en caché para lecturas rápidas. No asigna. Las lecturas más allá del final
/// devuelven ceros y marcan <see cref="Overrun"/> (protección frente a ficheros truncados).
/// </summary>
internal ref struct FlacBitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _bytePos;
    private ulong _cache;
    private int _cacheBits;

    public FlacBitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _bytePos = 0;
        _cache = 0;
        _cacheBits = 0;
        Overrun = false;
    }

    /// <summary>Se intentó leer más allá de los datos disponibles.</summary>
    public bool Overrun { get; private set; }

    /// <summary>Posición actual en bits desde el inicio.</summary>
    public readonly long BitPosition => ((long)_bytePos * 8) - _cacheBits;

    /// <summary>Indica si la posición está alineada a byte.</summary>
    public readonly bool IsByteAligned => (_cacheBits & 7) == 0;

    /// <summary>Bytes consumidos (redondeo hacia arriba).</summary>
    public readonly int BytesConsumed => (int)((BitPosition + 7) >> 3);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Refill()
    {
        while (_cacheBits <= 56)
        {
            if (_bytePos < _data.Length)
            {
                _cache |= (ulong)_data[_bytePos++] << (56 - _cacheBits);
            }
            else
            {
                // Relleno con ceros: el llamador detectará el error mediante CRC/Overrun.
                _bytePos++;
                if (_bytePos > _data.Length + 8)
                {
                    Overrun = true;
                }
            }

            _cacheBits += 8;
        }
    }

    /// <summary>Lee 0–32 bits sin signo.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadBits(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        if (_cacheBits < count)
        {
            Refill();
        }

        uint value = (uint)(_cache >> (64 - count));
        _cache <<= count;
        _cacheBits -= count;
        if (_bytePos > _data.Length && _cacheBits < 0)
        {
            Overrun = true;
        }

        return value;
    }

    /// <summary>Lee 0–32 bits con signo (complemento a dos).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadSignedBits(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        uint raw = ReadBits(count);
        int shift = 32 - count;
        return (int)(raw << shift) >> shift;
    }

    /// <summary>Lee 1–64 bits con signo (el canal "side" de un FLAC de 32 bits ocupa 33).</summary>
    public long ReadSignedBits64(int count)
    {
        int shift = 64 - count;
        return (long)(ReadBits64(count) << shift) >> shift;
    }

    /// <summary>Lee hasta 64 bits sin signo.</summary>
    public ulong ReadBits64(int count)
    {
        if (count <= 32)
        {
            return ReadBits(count);
        }

        ulong high = ReadBits(count - 32);
        return (high << 32) | ReadBits(32);
    }

    public bool ReadBit() => ReadBits(1) != 0;

    /// <summary>Cuenta ceros hasta el siguiente 1 (código unario) y consume el 1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadUnary()
    {
        uint zeros = 0;
        while (true)
        {
            if (_cacheBits == 0 || _cache == 0)
            {
                // Consumir la caché completa de ceros.
                zeros += (uint)_cacheBits;
                _cache = 0;
                _cacheBits = 0;
                Refill();
                if (Overrun)
                {
                    return zeros;
                }

                if (_cache == 0)
                {
                    continue;
                }
            }

            int lz = BitOperations.LeadingZeroCount(_cache);
            if (lz < _cacheBits)
            {
                zeros += (uint)lz;
                int consumed = lz + 1;
                _cache = consumed == 64 ? 0 : _cache << consumed;
                _cacheBits -= consumed;
                return zeros;
            }

            zeros += (uint)_cacheBits;
            _cache = 0;
            _cacheBits = 0;
            Refill();
            if (Overrun)
            {
                return zeros;
            }
        }
    }

    /// <summary>Decodifica un valor Rice con parámetro <paramref name="k"/> (con signo, zigzag).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadRice(int k)
    {
        uint q = ReadUnary();
        uint v = (q << k) | ReadBits(k);
        return (int)(v >> 1) ^ -(int)(v & 1);
    }

    /// <summary>Descarta bits hasta el siguiente límite de byte.</summary>
    public void AlignToByte()
    {
        int skip = _cacheBits & 7;
        if (skip != 0)
        {
            ReadBits(skip);
        }
    }

    /// <summary>
    /// Lee el número codificado "UTF-8" de la cabecera de trama (hasta 36 bits).
    /// Devuelve <c>false</c> si la codificación es inválida.
    /// </summary>
    public bool TryReadUtf8Number(out ulong value)
    {
        value = 0;
        uint first = ReadBits(8);
        int extra;
        if ((first & 0x80) == 0)
        {
            value = first;
            return true;
        }

        if ((first & 0xE0) == 0xC0)
        {
            value = first & 0x1F;
            extra = 1;
        }
        else if ((first & 0xF0) == 0xE0)
        {
            value = first & 0x0F;
            extra = 2;
        }
        else if ((first & 0xF8) == 0xF0)
        {
            value = first & 0x07;
            extra = 3;
        }
        else if ((first & 0xFC) == 0xF8)
        {
            value = first & 0x03;
            extra = 4;
        }
        else if ((first & 0xFE) == 0xFC)
        {
            value = first & 0x01;
            extra = 5;
        }
        else if (first == 0xFE)
        {
            value = 0;
            extra = 6;
        }
        else
        {
            return false;
        }

        for (int i = 0; i < extra; i++)
        {
            uint b = ReadBits(8);
            if ((b & 0xC0) != 0x80)
            {
                return false;
            }

            value = (value << 6) | (b & 0x3F);
        }

        return true;
    }
}
