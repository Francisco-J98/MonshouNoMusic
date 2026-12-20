using System;
using System.Threading;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Audio.Engine;

internal enum EngineCommandKind : byte
{
    None = 0,
    Play,
    PrepareNext,
    Pause,
    Resume,
    Stop,
    Seek,
    ApplySettings,
    SetDucking,
    SetVolume,
    SetMute,
    VoiceLoaded,
    VoiceFailed,
}

/// <summary>Comando para el hilo de bombeo (struct; se copia en una cola preasignada).</summary>
internal struct EngineCommand
{
    public EngineCommandKind Kind;
    public Track? Track;
    public Voice? Voice;
    public AudioSettings? Settings;
    public double Seconds;
    public float Value;
    public int RequestId;
    public bool Flag;
    public ErrorCode Error;
}

/// <summary>Cola MPSC acotada protegida con <see cref="Lock"/> (sin asignaciones al encolar).</summary>
internal sealed class EngineCommandQueue
{
    private readonly EngineCommand[] _items;
    private readonly Lock _gate = new();
    private int _head;
    private int _count;

    public EngineCommandQueue(int capacity) => _items = new EngineCommand[capacity];

    public bool TryEnqueue(in EngineCommand command)
    {
        lock (_gate)
        {
            if (_count == _items.Length)
            {
                return false;
            }

            _items[(_head + _count) % _items.Length] = command;
            _count++;
            return true;
        }
    }

    public bool TryDequeue(out EngineCommand command)
    {
        lock (_gate)
        {
            if (_count == 0)
            {
                command = default;
                return false;
            }

            command = _items[_head];
            _items[_head] = default;
            _head = (_head + 1) % _items.Length;
            _count--;
            return true;
        }
    }
}
