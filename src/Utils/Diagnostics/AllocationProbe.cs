using System;

namespace MonshouNoMusic.Utils.Diagnostics;

/// <summary>
/// Mide bytes asignados en el hilo actual dentro de un bloque. Herramienta para verificar
/// Zero-GC en hot-paths (tests de Fase 5 y aserciones en builds de depuración).
/// </summary>
/// <example>
/// <code>
/// using (var probe = AllocationProbe.Start())
/// {
///     ringBuffer.Write(samples);
///     probe.AssertZero("RingBuffer.Write");
/// }
/// </code>
/// </example>
public readonly struct AllocationProbe : IDisposable
{
    private readonly long _start;

    private AllocationProbe(long start) => _start = start;

    public static AllocationProbe Start() => new(GC.GetAllocatedBytesForCurrentThread());

    /// <summary>Bytes asignados desde <see cref="Start"/>.</summary>
    public long AllocatedBytes => GC.GetAllocatedBytesForCurrentThread() - _start;

    /// <summary>Lanza si hubo asignaciones (solo en DEBUG; en release es no-op).</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    public void AssertZero(string operation)
    {
        long bytes = AllocatedBytes;
        if (bytes != 0)
        {
            throw new InvalidOperationException($"Hot-path '{operation}' asignó {bytes} bytes.");
        }
    }

    public void Dispose()
    {
    }
}
