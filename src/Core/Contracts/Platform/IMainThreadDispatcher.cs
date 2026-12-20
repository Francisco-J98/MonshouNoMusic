using System;

namespace MonshouNoMusic.Core.Contracts.Platform;

/// <summary>
/// Ejecuta trabajo en el hilo principal de Godot. No usar en hot-paths: cada <c>Post</c> con
/// lambda que captura variables asigna un delegado. Para eventos frecuentes usar
/// <c>DeferredEventChannel&lt;T&gt;</c>.
/// </summary>
public interface IMainThreadDispatcher
{
    bool IsMainThread { get; }

    void Post(Action action);

    void Post<TState>(Action<TState> action, TState state);
}
