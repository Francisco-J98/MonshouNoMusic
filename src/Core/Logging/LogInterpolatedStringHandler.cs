using System;
using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MonshouNoMusic.Core.Logging;

/// <summary>
/// Manejador de cadenas interpoladas para <see cref="Logger.Log(LogLevel, LogCategory, ref LogInterpolatedStringHandler)"/>.
/// <list type="bullet">
/// <item>Si el nivel está deshabilitado, <c>shouldAppend = false</c>: los argumentos ni se formatean.</item>
/// <item>Los valores <see cref="ISpanFormattable"/> se formatean directamente al buffer sin boxing.</item>
/// <item>El buffer proviene de <see cref="ArrayPool{T}.Shared"/> (reutilizado, sin GC tras el calentamiento).</item>
/// </list>
/// </summary>
[InterpolatedStringHandler]
public ref struct LogInterpolatedStringHandler
{
    private const int MaxLength = 256;
    private char[]? _buffer;
    private int _length;

    public LogInterpolatedStringHandler(int literalLength, int formattedCount, LogLevel level, out bool shouldAppend)
    {
        if (!Logger.IsEnabled(level))
        {
            _buffer = null;
            _length = 0;
            shouldAppend = false;
            return;
        }

        _buffer = ArrayPool<char>.Shared.Rent(MaxLength);
        _length = 0;
        shouldAppend = true;
    }

    /// <summary>Indica si el handler está activo (nivel habilitado).</summary>
    public readonly bool IsEnabled => _buffer is not null;

    /// <summary>Contenido formateado.</summary>
    public readonly ReadOnlySpan<char> Text => _buffer is null ? default : _buffer.AsSpan(0, _length);

    public void AppendLiteral(string value) => AppendSpan(value.AsSpan());

    public void AppendFormatted(scoped ReadOnlySpan<char> value) => AppendSpan(value);

    public void AppendFormatted(string? value) => AppendSpan(value.AsSpan());

    public void AppendFormatted(char value) => AppendSpan([value]);

    public void AppendFormatted(bool value) => AppendSpan(value ? "true" : "false");

    // Sobrecargas explícitas sin parámetros opcionales: así C# las prefiere frente a la genérica
    // y el formateo de primitivos es Zero-GC incluso en builds Debug (JIT sin optimizar).
    public void AppendFormatted(int value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(int value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted(long value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(long value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted(float value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(float value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted(double value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(double value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted(uint value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(uint value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted(ulong value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(ulong value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted(TimeSpan value) => AppendSpanFormattable(value, null);

    public void AppendFormatted(TimeSpan value, string? format) => AppendSpanFormattable(value, format);

    public void AppendFormatted<T>(T value) => AppendFormatted(value, default(ReadOnlySpan<char>));

    public void AppendFormatted<T>(T value, string? format) => AppendFormatted(value, format.AsSpan());

    /// <remarks>
    /// <see cref="MethodImplOptions.AggressiveOptimization"/> fuerza código optimizado desde la primera
    /// llamada: el código Tier-0 del JIT no elimina el boxing de <c>value is ISpanFormattable</c>
    /// y asignaría en las primeras invocaciones.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AppendFormatted<T>(T value, scoped ReadOnlySpan<char> format)
    {
        if (_buffer is null || _length >= MaxLength)
        {
            return;
        }

        // Patrón reconocido por el JIT: para T valor, el "is" + cast no producen boxing.
        if (value is ISpanFormattable)
        {
            Span<char> dest = _buffer.AsSpan(_length, MaxLength - _length);
            if (((ISpanFormattable)value).TryFormat(dest, out int written, format, CultureInfo.InvariantCulture))
            {
                _length += written;
            }
            else
            {
                AppendSpan("…");
            }

            return;
        }

        // Ruta de respaldo (tipos no formateables): asigna; evitar en hot-paths.
        AppendSpan(value?.ToString());
    }

    private void AppendSpanFormattable<T>(T value, string? format) where T : ISpanFormattable
    {
        if (_buffer is null || _length >= MaxLength)
        {
            return;
        }

        Span<char> dest = _buffer.AsSpan(_length, MaxLength - _length);
        if (value.TryFormat(dest, out int written, format, CultureInfo.InvariantCulture))
        {
            _length += written;
        }
        else
        {
            AppendSpan("…");
        }
    }

    /// <summary>Devuelve el buffer al pool. Lo invoca <see cref="Logger"/>.</summary>
    internal void Release()
    {
        char[]? buffer = _buffer;
        _buffer = null;
        _length = 0;
        if (buffer is not null)
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    private void AppendSpan(scoped ReadOnlySpan<char> value)
    {
        if (_buffer is null)
        {
            return;
        }

        int count = Math.Min(value.Length, MaxLength - _length);
        if (count > 0)
        {
            value[..count].CopyTo(_buffer.AsSpan(_length));
            _length += count;
        }
    }
}
