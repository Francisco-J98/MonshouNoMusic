using System;
using MonshouNoMusic.Core.Primitives;

namespace MonshouNoMusic.Core.Logging;

/// <summary>
/// Registro de log almacenado por valor (sin referencias al heap): se copia a la cola del
/// <see cref="Logger"/> sin asignar.
/// </summary>
public struct LogEntry
{
    /// <summary>Marca temporal UTC en ticks.</summary>
    public long TimestampUtcTicks;

    /// <summary>Id del hilo productor.</summary>
    public int ThreadId;

    public LogLevel Level;

    public LogCategory Category;

    /// <summary>Mensaje (máx. 256 caracteres; se trunca el exceso).</summary>
    public FixedText256 Message;

    public readonly DateTime TimestampUtc => new(TimestampUtcTicks, DateTimeKind.Utc);
}
