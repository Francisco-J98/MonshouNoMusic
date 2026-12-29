using System;
using System.IO;
using System.Text;

namespace MonshouNoMusic.Core.Logging;

/// <summary>
/// Destino de log a fichero con rotación por tamaño (<c>app.log</c>, <c>app.1.log</c>, …).
/// Solo lo invoca el hilo consumidor del <see cref="Logger"/>.
/// </summary>
public sealed class FileLogSink : ILogSink, IDisposable
{
    private readonly string _directory;
    private readonly string _baseName;
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private static readonly UTF8Encoding Utf8 = new(false);
    private StreamWriter? _writer;
    private long _bytesWritten;
    private bool _disposed;

    /// <param name="directory">Directorio absoluto de logs (se crea si no existe).</param>
    /// <param name="baseName">Nombre base sin extensión.</param>
    /// <param name="maxBytes">Tamaño máximo por fichero antes de rotar.</param>
    /// <param name="maxFiles">Ficheros históricos conservados.</param>
    /// <param name="minimumLevel">Nivel mínimo.</param>
    public FileLogSink(string directory, string baseName = "app", long maxBytes = 2 * 1024 * 1024, int maxFiles = 3, LogLevel minimumLevel = LogLevel.Debug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        _directory = directory;
        _baseName = baseName;
        _maxBytes = Math.Max(64 * 1024, maxBytes);
        _maxFiles = Math.Clamp(maxFiles, 1, 20);
        MinimumLevel = minimumLevel;
        Directory.CreateDirectory(directory);
        OpenWriter();
    }

    public LogLevel MinimumLevel { get; }

    /// <summary>Ruta del fichero activo.</summary>
    public string CurrentPath => Path.Combine(_directory, _baseName + ".log");

    public void Write(in LogEntry entry)
    {
        if (_disposed)
        {
            return;
        }

        if (_writer is null)
        {
            OpenWriter();
            if (_writer is null)
            {
                return;
            }
        }

        Span<char> buffer = stackalloc char[LogFormatter.RecommendedBufferLength];
        if (LogFormatter.TryFormat(in entry, buffer, out int written))
        {
            _writer.Write(buffer[..written]);
            _writer.Write('\n');
            // Contador propio: BaseStream.Length no incluye lo que sigue en el búfer del StreamWriter.
            _bytesWritten += Utf8.GetByteCount(buffer[..written]) + 1;
        }

        if (_bytesWritten >= _maxBytes)
        {
            Rotate();
        }
    }

    public void Flush()
    {
        try
        {
            _writer?.Flush();
        }
        catch (IOException)
        {
            CloseWriter();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CloseWriter();
    }

    private void OpenWriter()
    {
        try
        {
            var stream = new FileStream(CurrentPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 16 * 1024, FileOptions.SequentialScan);
            _writer = new StreamWriter(stream, Utf8, 16 * 1024) { AutoFlush = false };
            _bytesWritten = stream.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writer = null;
        }
    }

    private void Rotate()
    {
        CloseWriter();
        try
        {
            for (int i = _maxFiles - 1; i >= 1; i--)
            {
                string src = Path.Combine(_directory, $"{_baseName}.{i}.log");
                string dst = Path.Combine(_directory, $"{_baseName}.{i + 1}.log");
                if (File.Exists(src))
                {
                    File.Move(src, dst, overwrite: true);
                }
            }

            File.Move(CurrentPath, Path.Combine(_directory, $"{_baseName}.1.log"), overwrite: true);
            string overflow = Path.Combine(_directory, $"{_baseName}.{_maxFiles + 1}.log");
            if (File.Exists(overflow))
            {
                File.Delete(overflow);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si la rotación falla se sigue escribiendo en el fichero actual.
        }

        OpenWriter();
    }

    private void CloseWriter()
    {
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
        }
        catch (IOException)
        {
            // El fichero puede haber desaparecido (SD expulsada): se ignora.
        }

        _writer = null;
    }
}
