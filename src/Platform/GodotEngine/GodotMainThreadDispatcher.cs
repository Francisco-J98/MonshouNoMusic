using System;
using System.Collections.Concurrent;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.Platform.GodotEngine;

/// <summary>
/// Cola de trabajo hacia el hilo principal, drenada por <c>AppBootstrap._Process</c>.
/// Para operaciones poco frecuentes (finalización de tareas async, diálogos). No usar para
/// eventos por frame: ver <c>DeferredEventChannel&lt;T&gt;</c>.
/// </summary>
public sealed class GodotMainThreadDispatcher : IMainThreadDispatcher
{
    private const int MaxItemsPerFrame = 256;
    private readonly ConcurrentQueue<WorkItem> _queue = new();
    private readonly int _mainThreadId;

    public GodotMainThreadDispatcher()
    {
        _mainThreadId = Environment.CurrentManagedThreadId;
    }

    public bool IsMainThread => Environment.CurrentManagedThreadId == _mainThreadId;

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _queue.Enqueue(new WorkItem(static s => ((Action)s!).Invoke(), action));
    }

    public void Post<TState>(Action<TState> action, TState state)
    {
        ArgumentNullException.ThrowIfNull(action);
        _queue.Enqueue(new WorkItem(static s => ((IInvoker)s!).Invoke(), new Invoker<TState>(action, state)));
    }

    /// <summary>Ejecuta el trabajo pendiente (máx. <see cref="MaxItemsPerFrame"/> por frame).</summary>
    public int Drain()
    {
        int processed = 0;
        while (processed < MaxItemsPerFrame && _queue.TryDequeue(out WorkItem item))
        {
            processed++;
            try
            {
                item.Callback(item.State);
            }
            catch (Exception ex)
            {
                Logger.Exception(LogCategory.Platform, ex, "MainThreadDispatcher");
            }
        }

        return processed;
    }

    private readonly record struct WorkItem(Action<object?> Callback, object? State);

    private interface IInvoker
    {
        void Invoke();
    }

    private sealed class Invoker<TState>(Action<TState> action, TState state) : IInvoker
    {
        public void Invoke() => action(state);
    }
}
