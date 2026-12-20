using System;
using System.Threading;

namespace MonshouNoMusic.Core.Events;

/// <summary>
/// Canal de eventos para cruzar hilos: cualquier hilo encola (<see cref="Enqueue"/>) y el hilo
/// principal drena (<see cref="Dispatch"/>, típicamente en <c>_Process</c>) publicando en un
/// <see cref="EventChannel{TEvent}"/>. Usa una cola circular preasignada: no asigna.
/// Si la cola está llena el evento más antiguo se sobrescribe (y se contabiliza) cuando
/// <c>overwriteOldest</c> es verdadero; si no, se descarta el nuevo.
/// </summary>
public sealed class DeferredEventChannel<TEvent> where TEvent : struct
{
    private readonly Lock _gate = new();
    private readonly TEvent[] _queue;
    private readonly TEvent[] _scratch;
    private readonly bool _overwriteOldest;
    private int _head;
    private int _count;
    private long _dropped;
    private bool _dispatching;

    public DeferredEventChannel(EventChannel<TEvent> target, int capacity = 256, bool overwriteOldest = true)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Target = target;
        _queue = new TEvent[capacity];
        _scratch = new TEvent[capacity];
        _overwriteOldest = overwriteOldest;
    }

    /// <summary>Canal síncrono destino.</summary>
    public EventChannel<TEvent> Target { get; }

    /// <summary>Eventos perdidos por saturación.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>Encola desde cualquier hilo.</summary>
    public void Enqueue(in TEvent e)
    {
        lock (_gate)
        {
            if (_count == _queue.Length)
            {
                _dropped++;
                if (!_overwriteOldest)
                {
                    return;
                }

                _head = (_head + 1) % _queue.Length;
                _count--;
            }

            _queue[(_head + _count) % _queue.Length] = e;
            _count++;
        }
    }

    /// <summary>Publica todo lo encolado. Solo desde el hilo principal.</summary>
    /// <returns>Eventos despachados.</returns>
    public int Dispatch()
    {
        if (_dispatching)
        {
            return 0; // Reentrada desde un listener: se despachará en la siguiente llamada.
        }

        _dispatching = true;
        try
        {
            return DispatchCore();
        }
        finally
        {
            _dispatching = false;
        }
    }

    private int DispatchCore()
    {
        int n;
        lock (_gate)
        {
            n = _count;
            for (int i = 0; i < n; i++)
            {
                int idx = (_head + i) % _queue.Length;
                _scratch[i] = _queue[idx];
                _queue[idx] = default;
            }

            _head = 0;
            _count = 0;
        }

        for (int i = 0; i < n; i++)
        {
            Target.Publish(in _scratch[i]);
            _scratch[i] = default;
        }

        return n;
    }
}
