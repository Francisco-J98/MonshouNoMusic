using System;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Audio;

/// <summary>Cola de reproducción con orden aleatorio estable y modos de repetición.</summary>
public interface IPlaybackQueue
{
    int Count { get; }

    int CurrentIndex { get; }

    RepeatMode Repeat { get; set; }

    ShuffleMode Shuffle { get; set; }

    TrackId Current { get; }

    /// <summary>Sustituye la cola completa.</summary>
    void SetQueue(ReadOnlySpan<TrackId> tracks, int startIndex);

    void Enqueue(ReadOnlySpan<TrackId> tracks);

    /// <summary>Inserta tras la pista actual ("reproducir a continuación").</summary>
    void EnqueueNext(ReadOnlySpan<TrackId> tracks);

    void RemoveAt(int index);

    void Move(int fromIndex, int toIndex);

    void Clear();

    /// <summary>Pista que sonará tras la actual sin avanzar (para precarga gapless).</summary>
    TrackId PeekNext();

    bool MoveNext(bool userInitiated);

    bool MovePrevious();

    bool JumpTo(int index);

    /// <summary>
    /// Mueve la posición actual a la aparición de <paramref name="id"/> más cercana por delante de la actual
    /// (o, si no hay, a la primera). <c>false</c> si la pista no está en la cola.
    /// </summary>
    bool JumpToTrack(TrackId id);

    /// <summary>Copia el orden efectivo a <paramref name="destination"/> sin asignar.</summary>
    int CopyTo(Span<TrackId> destination, int offset);
}
