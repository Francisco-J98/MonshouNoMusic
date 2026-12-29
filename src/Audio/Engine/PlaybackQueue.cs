using System;
using System.Collections.Generic;
using System.Threading;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Audio.Engine;

/// <summary>
/// Cola de reproducción segura entre hilos (UI, hilo de bombeo, pool). El orden aleatorio es una
/// permutación estable (Fisher–Yates) que mantiene la pista actual en su sitio al activarse, de modo
/// que "anterior" funciona en modo aleatorio.
/// </summary>
public sealed class PlaybackQueue : IPlaybackQueue
{
    private readonly Lock _gate = new();
    private readonly List<TrackId> _items = new(1024);
    private int[] _order = [];
    private int _position = -1;
    private RepeatMode _repeat;
    private ShuffleMode _shuffle;
    private readonly Random _random = new();

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    public int CurrentIndex
    {
        get
        {
            lock (_gate)
            {
                return _position;
            }
        }
    }

    public RepeatMode Repeat
    {
        get
        {
            lock (_gate)
            {
                return _repeat;
            }
        }
        set
        {
            lock (_gate)
            {
                _repeat = value;
            }
        }
    }

    public ShuffleMode Shuffle
    {
        get
        {
            lock (_gate)
            {
                return _shuffle;
            }
        }
        set
        {
            lock (_gate)
            {
                if (_shuffle == value)
                {
                    return;
                }

                int currentItem = _position >= 0 && _position < _order.Length ? _order[_position] : -1;
                _shuffle = value;
                RebuildOrder(currentItem);
            }
        }
    }

    public TrackId Current
    {
        get
        {
            lock (_gate)
            {
                return CurrentUnsafe();
            }
        }
    }

    public void SetQueue(ReadOnlySpan<TrackId> tracks, int startIndex)
    {
        lock (_gate)
        {
            _items.Clear();
            foreach (TrackId t in tracks)
            {
                _items.Add(t);
            }

            int start = _items.Count == 0 ? -1 : Math.Clamp(startIndex, 0, _items.Count - 1);
            RebuildOrder(start);
        }
    }

    public void Enqueue(ReadOnlySpan<TrackId> tracks)
    {
        lock (_gate)
        {
            foreach (TrackId t in tracks)
            {
                _items.Add(t);
            }

            AppendToOrder(tracks.Length);
        }
    }

    public void EnqueueNext(ReadOnlySpan<TrackId> tracks)
    {
        lock (_gate)
        {
            int current = CurrentItemUnsafe();
            int insertAt = current < 0 ? _items.Count : current + 1;
            for (int i = 0; i < tracks.Length; i++)
            {
                _items.Insert(insertAt + i, tracks[i]);
            }

            // Reconstruir manteniendo lo insertado justo después de la actual en ambos modos.
            int[] order = new int[_items.Count];
            int pos = 0;
            if (_shuffle == ShuffleMode.On && current >= 0)
            {
                for (int i = 0; i < _order.Length && i <= _position; i++)
                {
                    order[pos++] = Remap(_order[i], insertAt, tracks.Length);
                }

                for (int i = 0; i < tracks.Length; i++)
                {
                    order[pos++] = insertAt + i;
                }

                for (int i = _position + 1; i < _order.Length; i++)
                {
                    order[pos++] = Remap(_order[i], insertAt, tracks.Length);
                }

                _order = order;
            }
            else
            {
                RebuildOrder(current);
            }
        }
    }

    public void RemoveAt(int index)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_order.Length)
            {
                return;
            }

            int item = _order[index];
            _items.RemoveAt(item);
            var order = new int[_order.Length - 1];
            for (int i = 0, j = 0; i < _order.Length; i++)
            {
                if (i == index)
                {
                    continue;
                }

                int v = _order[i];
                order[j++] = v > item ? v - 1 : v;
            }

            _order = order;
            if (index < _position)
            {
                _position--;
            }
            else if (index == _position)
            {
                _position = Math.Min(_position, _order.Length - 1);
            }
        }
    }

    public void Move(int fromIndex, int toIndex)
    {
        lock (_gate)
        {
            if ((uint)fromIndex >= (uint)_order.Length || (uint)toIndex >= (uint)_order.Length || fromIndex == toIndex)
            {
                return;
            }

            int moving = _order[fromIndex];
            if (fromIndex < toIndex)
            {
                Array.Copy(_order, fromIndex + 1, _order, fromIndex, toIndex - fromIndex);
            }
            else
            {
                Array.Copy(_order, toIndex, _order, toIndex + 1, fromIndex - toIndex);
            }

            _order[toIndex] = moving;
            if (_position == fromIndex)
            {
                _position = toIndex;
            }
            else if (fromIndex < _position && toIndex >= _position)
            {
                _position--;
            }
            else if (fromIndex > _position && toIndex <= _position)
            {
                _position++;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _order = [];
            _position = -1;
        }
    }

    public TrackId PeekNext()
    {
        lock (_gate)
        {
            int next = NextPositionUnsafe(userInitiated: false);
            return next < 0 ? TrackId.None : _items[_order[next]];
        }
    }

    public bool MoveNext(bool userInitiated)
    {
        lock (_gate)
        {
            int next = NextPositionUnsafe(userInitiated);
            if (next < 0)
            {
                return false;
            }

            _position = next;
            return true;
        }
    }

    public bool MovePrevious()
    {
        lock (_gate)
        {
            if (_order.Length == 0)
            {
                return false;
            }

            if (_position > 0)
            {
                _position--;
                return true;
            }

            if (_repeat == RepeatMode.All)
            {
                _position = _order.Length - 1;
                return true;
            }

            return false;
        }
    }

    public bool JumpTo(int index)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_order.Length)
            {
                return false;
            }

            _position = index;
            return true;
        }
    }

    public bool JumpToTrack(TrackId id)
    {
        lock (_gate)
        {
            int n = _order.Length;
            int start = Math.Max(0, _position);
            for (int step = 1; step <= n; step++)
            {
                int pos = (start + step) % n;
                if (_items[_order[pos]] == id)
                {
                    _position = pos;
                    return true;
                }
            }

            return false;
        }
    }

    public int CopyTo(Span<TrackId> destination, int offset)
    {
        lock (_gate)
        {
            int count = Math.Min(destination.Length, Math.Max(0, _order.Length - offset));
            for (int i = 0; i < count; i++)
            {
                destination[i] = _items[_order[offset + i]];
            }

            return count;
        }
    }

    private int NextPositionUnsafe(bool userInitiated)
    {
        if (_order.Length == 0)
        {
            return -1;
        }

        if (_repeat == RepeatMode.One && !userInitiated)
        {
            return _position;
        }

        if (_position + 1 < _order.Length)
        {
            return _position + 1;
        }

        return _repeat != RepeatMode.Off ? 0 : -1;
    }

    private TrackId CurrentUnsafe() => _position >= 0 && _position < _order.Length ? _items[_order[_position]] : TrackId.None;

    private int CurrentItemUnsafe() => _position >= 0 && _position < _order.Length ? _order[_position] : -1;

    private static int Remap(int item, int insertAt, int count) => item >= insertAt ? item + count : item;

    private void AppendToOrder(int added)
    {
        int oldLength = _order.Length;
        Array.Resize(ref _order, _items.Count);
        for (int i = 0; i < added; i++)
        {
            _order[oldLength + i] = oldLength + i;
        }

        if (_shuffle == ShuffleMode.On && added > 1)
        {
            // Barajar solo lo añadido, detrás de lo ya existente.
            for (int i = _order.Length - 1; i > oldLength; i--)
            {
                int j = _random.Next(oldLength, i + 1);
                (_order[i], _order[j]) = (_order[j], _order[i]);
            }
        }

        if (_position < 0 && _order.Length > 0)
        {
            _position = 0;
        }
    }

    /// <summary>Reconstruye el orden. En aleatorio, la pista actual queda primera.</summary>
    private void RebuildOrder(int currentItem)
    {
        int n = _items.Count;
        _order = new int[n];
        for (int i = 0; i < n; i++)
        {
            _order[i] = i;
        }

        if (n == 0)
        {
            _position = -1;
            return;
        }

        if (_shuffle == ShuffleMode.On)
        {
            for (int i = n - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (_order[i], _order[j]) = (_order[j], _order[i]);
            }

            if (currentItem >= 0)
            {
                int at = Array.IndexOf(_order, currentItem);
                (_order[0], _order[at]) = (_order[at], _order[0]);
                _position = 0;
            }
            else
            {
                _position = 0;
            }
        }
        else
        {
            _position = currentItem >= 0 ? currentItem : 0;
        }
    }
}
