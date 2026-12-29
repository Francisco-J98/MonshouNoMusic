using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.UI.Data;

/// <summary>
/// Estado observable de la pista en curso para las vistas. En lugar de eventos con delegados, cada vista
/// compara <see cref="Version"/> en <c>_Process</c> (un entero: Zero-GC) y se refresca solo si cambió.
/// </summary>
public sealed class NowPlayingModel
{
    public Track? Track { get; private set; }

    public int Version { get; private set; }

    public TrackId TrackId => Track?.Id ?? TrackId.None;

    public void Set(Track? track)
    {
        if (ReferenceEquals(track, Track))
        {
            return;
        }

        Track = track;
        Version++;
    }

    /// <summary>Fuerza el refresco (p. ej. metadatos editados de la pista actual).</summary>
    public void Touch() => Version++;
}
