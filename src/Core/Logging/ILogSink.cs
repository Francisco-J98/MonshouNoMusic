namespace MonshouNoMusic.Core.Logging;

/// <summary>
/// Destino de logs. Se invoca SIEMPRE desde el hilo consumidor del <see cref="Logger"/>,
/// nunca desde hot-paths, por lo que una implementación puede realizar E/S.
/// </summary>
public interface ILogSink
{
    /// <summary>Nivel mínimo aceptado por este destino.</summary>
    LogLevel MinimumLevel { get; }

    /// <summary>Escribe un registro.</summary>
    void Write(in LogEntry entry);

    /// <summary>Vuelca buffers pendientes.</summary>
    void Flush();
}
