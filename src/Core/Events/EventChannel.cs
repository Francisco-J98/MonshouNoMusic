using System;
using System.Threading;

namespace MonshouNoMusic.Core.Events;

/// <summary>
/// Canal de eventos síncrono sin asignaciones en <see cref="Publish"/>.
/// <para>
/// Suscripción/desuscripción usan copy-on-write (asignan, pero no son hot-path). La publicación
/// itera una instantánea inmutable del array, por lo que un listener puede desuscribirse durante
/// la notificación sin efectos colaterales.
/// </para>
/// <para>Hilo: publicar desde el hilo principal. Para hilos de fondo usar <see cref="DeferredEventChannel{TEvent}"/>.</para>
/// </summary>
public sealed class EventChannel<TEvent> where TEvent : struct
{
    private readonly Lock _gate = new();
    private IEventListener<TEvent>[] _listeners = [];

    /// <summary>Número de suscriptores.</summary>
    public int ListenerCount => Volatile.Read(ref _listeners).Length;

    public void Subscribe(IEventListener<TEvent> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_gate)
        {
            IEventListener<TEvent>[] current = _listeners;
            if (Array.IndexOf(current, listener) >= 0)
            {
                return;
            }

            var next = new IEventListener<TEvent>[current.Length + 1];
            current.CopyTo(next, 0);
            next[^1] = listener;
            Volatile.Write(ref _listeners, next);
        }
    }

    public void Unsubscribe(IEventListener<TEvent> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_gate)
        {
            IEventListener<TEvent>[] current = _listeners;
            int index = Array.IndexOf(current, listener);
            if (index < 0)
            {
                return;
            }

            if (current.Length == 1)
            {
                Volatile.Write(ref _listeners, []);
                return;
            }

            var next = new IEventListener<TEvent>[current.Length - 1];
            Array.Copy(current, 0, next, 0, index);
            Array.Copy(current, index + 1, next, index, current.Length - index - 1);
            Volatile.Write(ref _listeners, next);
        }
    }

    /// <summary>Notifica a todos los suscriptores. Sin asignaciones.</summary>
    public void Publish(in TEvent e)
    {
        IEventListener<TEvent>[] snapshot = Volatile.Read(ref _listeners);
        for (int i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].OnEvent(in e);
        }
    }

    /// <summary>Elimina todos los suscriptores.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            Volatile.Write(ref _listeners, []);
        }
    }
}
