using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Platform.Abstractions;

/// <summary>Elemento del catálogo que ve un navegador multimedia externo (Android Auto, asistente).</summary>
public readonly record struct BrowseItem(string Id, string Title, string Subtitle, bool Browsable, bool Playable);

/// <summary>
/// Catálogo de la biblioteca para navegadores multimedia externos (Android Auto): un árbol de dos niveles
/// con la cola, las playlists, álbumes, artistas, favoritas y añadidas recientemente.
/// <para>No depende de Android: el plugin solo transporta ids y textos. Los ids son estables entre
/// llamadas (un álbum se identifica por su nombre y artista codificados, no por su posición).</para>
/// <para>Las listas se limitan (<see cref="MaxTracks"/>, <see cref="MaxGroups"/>): la pantalla de un coche
/// no está pensada para recorrer miles de filas y Android limita el tamaño de cada respuesta.</para>
/// </summary>
public sealed class MediaBrowseCatalog
{
    public const string Root = "root";
    public const string Queue = "queue";
    public const string Playlists = "playlists";
    public const string Albums = "albums";
    public const string Artists = "artists";
    public const string Favorites = "favorites";
    public const string Recent = "recent";
    public const string ShuffleAll = "shuffle";

    public const int MaxTracks = 500;
    public const int MaxGroups = 1000;
    private const int RecentCount = 100;
    private const int ShuffleCount = 2000;
    private const char Separator = '\u001f';

    private readonly ILibraryRepository _library;
    private readonly IPlaylistRepository? _playlists;
    private readonly IPlaybackQueue _queue;

    public MediaBrowseCatalog(ILibraryRepository library, IPlaylistRepository? playlists, IPlaybackQueue queue)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _playlists = playlists;
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    /// <summary>Reproduce una lista empezando en un índice. <c>shuffle</c>: activar el modo aleatorio.</summary>
    public Action<TrackId[], int, bool>? PlayTracks { get; set; }

    /// <summary>Salta a una posición de la cola actual.</summary>
    public Action<int>? PlayQueueIndex { get; set; }

    /// <summary>Continúa con lo que hubiera en la cola (orden «reproduce música» sin más detalles).</summary>
    public Action? Resume { get; set; }

    // ------------------------------------------------------------------ Navegación

    public async ValueTask<IReadOnlyList<BrowseItem>> GetChildrenAsync(string parentId, CancellationToken cancellationToken)
    {
        switch (parentId)
        {
            case Root:
                return
                [
                    new BrowseItem(ShuffleAll, "Todo en aleatorio", string.Empty, false, true),
                    new BrowseItem(Queue, "Cola actual", string.Empty, true, false),
                    new BrowseItem(Playlists, "Playlists", string.Empty, true, false),
                    new BrowseItem(Albums, "Álbumes", string.Empty, true, false),
                    new BrowseItem(Artists, "Artistas", string.Empty, true, false),
                    new BrowseItem(Favorites, "Favoritas", string.Empty, true, false),
                    new BrowseItem(Recent, "Añadidas recientemente", string.Empty, true, false),
                ];
            case Playlists:
                return await PlaylistItemsAsync(cancellationToken).ConfigureAwait(false);
            case Albums:
                return await GroupItemsAsync(LibraryGroupKind.Album, cancellationToken).ConfigureAwait(false);
            case Artists:
                return await GroupItemsAsync(LibraryGroupKind.Artist, cancellationToken).ConfigureAwait(false);
            default:
                TrackId[] ids = await ResolveTracksAsync(parentId, cancellationToken).ConfigureAwait(false);
                return await TrackItemsAsync(parentId, ids, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<IReadOnlyList<BrowseItem>> PlaylistItemsAsync(CancellationToken cancellationToken)
    {
        if (_playlists is null)
        {
            return [];
        }

        IReadOnlyList<Playlist> all = await _playlists.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<BrowseItem>(Math.Min(all.Count, MaxGroups));
        for (int i = 0; i < all.Count && items.Count < MaxGroups; i++)
        {
            Playlist p = all[i];
            string subtitle = p.Kind == PlaylistKind.Smart ? "Playlist inteligente" : CountLabel(p.TrackCount);
            items.Add(new BrowseItem(PlaylistNode(p.Id), p.Name, subtitle, true, false));
        }

        return items;
    }

    private async ValueTask<IReadOnlyList<BrowseItem>> GroupItemsAsync(LibraryGroupKind kind, CancellationToken cancellationToken)
    {
        IReadOnlyList<LibraryGroup> groups = await _library.GetGroupsAsync(kind, null, cancellationToken).ConfigureAwait(false);
        var items = new List<BrowseItem>(Math.Min(groups.Count, MaxGroups));
        for (int i = 0; i < groups.Count && items.Count < MaxGroups; i++)
        {
            LibraryGroup g = groups[i];
            string id = kind == LibraryGroupKind.Album ? AlbumNode(g.Name, g.Artist) : ArtistNode(g.Name);
            string subtitle = kind == LibraryGroupKind.Album && g.Artist.Length > 0 ? g.Artist : CountLabel(g.TrackCount);
            items.Add(new BrowseItem(id, g.Name, subtitle, true, false));
        }

        return items;
    }

    private async ValueTask<IReadOnlyList<BrowseItem>> TrackItemsAsync(string parentId, TrackId[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
        {
            return [];
        }

        var tracks = new Track?[ids.Length];
        await _library.GetTracksAsync(ids, tracks, cancellationToken).ConfigureAwait(false);
        var items = new List<BrowseItem>(ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            if (tracks[i] is { } t)
            {
                // El índice va en el id: al pulsar se reproduce la lista entera desde esa canción.
                items.Add(new BrowseItem(TrackNode(i, parentId), t.DisplayTitle, t.Metadata.Artist, false, true));
            }
        }

        return items;
    }

    /// <summary>Pistas de un nodo navegable (cola, favoritas, recientes, una playlist, un álbum o un artista).</summary>
    public async ValueTask<TrackId[]> ResolveTracksAsync(string nodeId, CancellationToken cancellationToken)
    {
        if (nodeId == Queue)
        {
            var queue = new TrackId[Math.Min(_queue.Count, MaxTracks)];
            int copied = _queue.CopyTo(queue, 0);
            return copied == queue.Length ? queue : queue[..copied];
        }

        if (nodeId == Favorites)
        {
            return await QueryAsync(TrackQuery.All with { FavoritesOnly = true }, MaxTracks, cancellationToken).ConfigureAwait(false);
        }

        if (nodeId == Recent)
        {
            return await QueryAsync(TrackQuery.All with { SortBy = TrackField.DateAdded, Direction = SortDirection.Descending }, RecentCount, cancellationToken).ConfigureAwait(false);
        }

        if (nodeId.StartsWith("pl:", StringComparison.Ordinal))
        {
            if (_playlists is null || !long.TryParse(nodeId.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out long playlistId))
            {
                return [];
            }

            var buffer = new TrackId[MaxTracks];
            int n = await _playlists.GetTrackIdsAsync(new PlaylistId(playlistId), 0, buffer, cancellationToken).ConfigureAwait(false);
            return n == buffer.Length ? buffer : buffer[..Math.Max(0, n)];
        }

        if (nodeId.StartsWith("al:", StringComparison.Ordinal) && TryDecode(nodeId.AsSpan(3), out string album, out string albumArtist))
        {
            TrackQuery query = TrackQuery.All with { AlbumFilter = album, ArtistFilter = albumArtist.Length > 0 ? albumArtist : null, SortBy = TrackField.TrackNumber };
            TrackId[] result = await QueryAsync(query, MaxTracks, cancellationToken).ConfigureAwait(false);
            if (result.Length == 0 && albumArtist.Length > 0)
            {
                // Recopilatorios: el artista del álbum no coincide con el de cada pista.
                result = await QueryAsync(query with { ArtistFilter = null }, MaxTracks, cancellationToken).ConfigureAwait(false);
            }

            return result;
        }

        if (nodeId.StartsWith("ar:", StringComparison.Ordinal) && TryDecode(nodeId.AsSpan(3), out string artist, out _))
        {
            return await QueryAsync(TrackQuery.All with { ArtistFilter = artist, SortBy = TrackField.Album }, MaxTracks, cancellationToken).ConfigureAwait(false);
        }

        return [];
    }

    private async ValueTask<TrackId[]> QueryAsync(TrackQuery query, int limit, CancellationToken cancellationToken)
    {
        var buffer = new TrackId[limit];
        int n = await _library.QueryTrackIdsAsync(query, 0, buffer, cancellationToken).ConfigureAwait(false);
        return n == buffer.Length ? buffer : buffer[..Math.Max(0, n)];
    }

    // ------------------------------------------------------------------ Reproducción

    /// <summary>Reproduce el elemento elegido en la pantalla del coche. Falso si el id no es válido.</summary>
    public async ValueTask<bool> PlayAsync(string mediaId, CancellationToken cancellationToken)
    {
        if (mediaId == ShuffleAll)
        {
            TrackId[] all = await QueryAsync(TrackQuery.All, ShuffleCount, cancellationToken).ConfigureAwait(false);
            if (all.Length == 0)
            {
                return false;
            }

            PlayTracks?.Invoke(all, Random.Shared.Next(all.Length), true);
            return true;
        }

        if (!TryParseTrackNode(mediaId, out int index, out string parent))
        {
            return false;
        }

        if (parent == Queue)
        {
            if (index >= _queue.Count)
            {
                return false;
            }

            PlayQueueIndex?.Invoke(index);
            return true;
        }

        TrackId[] ids = await ResolveTracksAsync(parent, cancellationToken).ConfigureAwait(false);
        if (index >= ids.Length)
        {
            return false;
        }

        PlayTracks?.Invoke(ids, index, false);
        return true;
    }

    /// <summary>
    /// Orden de voz («reproduce …»). Sin texto: continúa la cola o, si está vacía, mezcla toda la biblioteca.
    /// Con texto: busca en la biblioteca (título, artista, álbum) y reproduce los resultados.
    /// </summary>
    public async ValueTask<bool> PlaySearchAsync(string? query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            if (_queue.Count > 0)
            {
                Resume?.Invoke();
                return true;
            }

            return await PlayAsync(ShuffleAll, cancellationToken).ConfigureAwait(false);
        }

        TrackId[] found = await QueryAsync(TrackQuery.All with { SearchText = query }, 200, cancellationToken).ConfigureAwait(false);
        if (found.Length == 0)
        {
            return false;
        }

        PlayTracks?.Invoke(found, 0, false);
        return true;
    }

    // ------------------------------------------------------------------ Ids

    public static string PlaylistNode(PlaylistId id) => string.Concat("pl:", id.Value.ToString(CultureInfo.InvariantCulture));

    public static string AlbumNode(string album, string artist) => string.Concat("al:", Encode(album, artist));

    public static string ArtistNode(string artist) => string.Concat("ar:", Encode(artist, string.Empty));

    public static string TrackNode(int index, string parentId) =>
        string.Concat("t:", index.ToString(CultureInfo.InvariantCulture), ":", parentId);

    /// <summary>«t:12:pl:3» → (12, «pl:3»). Rechaza índices negativos o absurdos.</summary>
    public static bool TryParseTrackNode(string mediaId, out int index, out string parentId)
    {
        index = -1;
        parentId = string.Empty;
        if (string.IsNullOrEmpty(mediaId) || !mediaId.StartsWith("t:", StringComparison.Ordinal))
        {
            return false;
        }

        int cut = mediaId.IndexOf(':', 2);
        if (cut < 3 || cut == mediaId.Length - 1
            || !int.TryParse(mediaId.AsSpan(2, cut - 2), NumberStyles.None, CultureInfo.InvariantCulture, out index)
            || index < 0 || index >= MaxTracks)
        {
            index = -1;
            return false;
        }

        parentId = mediaId[(cut + 1)..];
        return true;
    }

    private static string Encode(string first, string second)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(string.Concat(first, Separator.ToString(), second));
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static bool TryDecode(ReadOnlySpan<char> encoded, out string first, out string second)
    {
        first = string.Empty;
        second = string.Empty;
        if (encoded.IsEmpty || encoded.Length > 4096)
        {
            return false;
        }

        string padded = encoded.ToString().Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
        var bytes = new byte[padded.Length];
        if (!Convert.TryFromBase64String(padded, bytes, out int written))
        {
            return false;
        }

        string text = Encoding.UTF8.GetString(bytes, 0, written);
        int cut = text.IndexOf(Separator, StringComparison.Ordinal);
        if (cut < 0)
        {
            return false;
        }

        first = text[..cut];
        second = text[(cut + 1)..];
        return first.Length > 0;
    }

    private static string CountLabel(int count) =>
        count == 1 ? "1 canción" : string.Create(CultureInfo.InvariantCulture, $"{count} canciones");
}
