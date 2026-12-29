using System;
using Godot;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.Platform.GodotEngine;

/// <summary>
/// Destino de log hacia la salida de Godot (panel Output del editor / logcat en Android).
/// Se ejecuta en el hilo consumidor del <see cref="MonshouNoMusic.Core.Logging.Logger"/>; la conversión a <see cref="string"/>
/// que exige la API de Godot ocurre ahí, nunca en el hilo productor ni en hot-paths.
/// </summary>
public sealed class GodotLogSink : ILogSink
{
    public GodotLogSink(LogLevel minimumLevel = LogLevel.Info) => MinimumLevel = minimumLevel;

    public LogLevel MinimumLevel { get; }

    public void Write(in LogEntry entry)
    {
        Span<char> buffer = stackalloc char[LogFormatter.RecommendedBufferLength];
        if (!LogFormatter.TryFormat(in entry, buffer, out int written))
        {
            return;
        }

        string line = new(buffer[..written]);
        switch (entry.Level)
        {
            case LogLevel.Critical:
            case LogLevel.Error:
                GD.PushError(line);
                GD.PrintErr(line);
                break;
            case LogLevel.Warning:
                GD.PushWarning(line);
                GD.Print(line);
                break;
            default:
                GD.Print(line);
                break;
        }
    }

    public void Flush()
    {
    }
}
