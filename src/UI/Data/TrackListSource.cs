using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Data;

/// <summary>
/// Fuente de datos paginada para listas de pistas (biblioteca, álbum, artista, playlist, cola).
/// <list type="bullet">
/// <item>Los <b>ids</b> del resultado se cargan completos (8 bytes × N: 400 KB para 50 000 pistas) en un
/// hilo de fondo: permite contar, reproducir la lista entera (<c>PlayQueue(span)</c>) y saltar a
/// cualquier posición sin consultas adicionales.</item>
/// <item>Los objetos <see cref="Track"/> se piden por <b>páginas de 128</b> bajo demanda y se mantienen
/// en una LRU de 24 páginas (~3 000 pistas en RAM como máximo).</item>
/// <item>Los textos derivados (subtítulo "Artista · Álbum") se construyen al llegar la página, en segundo
/// plano: el <see cref="Bind"/> del scroll solo lee arrays (Zero-GC).</item>
/// <item>SQLite (Microsoft.Data.Sqlite) es síncrono por dentro, así que toda consulta va en
/// <see cref="Task.Run(Func{Task})"/>; las continuaciones vuelven al hilo principal por el
/// <c>SynchronizationContext</c> de Godot.</item>
/// </list>
/// </summary>
public sealed class TrackListSource : IVirtualListDataSource<Control>
{
    public const int PageSize = 128;
    public const int MaxPages = 24;

    /// <summary>Carga los ids del resultado (se ejecuta en un hilo de fondo).</summary>
    public delegate Task<TrackId[]> IdLoader(CancellationToken cancellationToken);

    private readonly ILibraryRepository _repository;
    private TrackId[] _ids = [];
    private int _count;
    private Track?[]?[] _pages = [];
    private string[]?[] _subtitles = [];
    private string[]?[] _titles = [];
    private int[] _pageStamp = [];
    private bool[] _pageLoading = [];
    private int _loadedPages;
    private int _stamp;
    private int _generation;
    private CancellationTokenSource? _cts;

    public TrackListSource(ILibraryRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public IdLoader? Loader { get; set; }

    public int Count => _count;

    public ReadOnlySpan<TrackId> Ids => _ids.AsSpan(0, _count);

    public bool IsLoading { get; private set; }

    /// <summary>Pista en reproducción (para resaltar su fila).</summary>
    public TrackId Playing { get; set; }

    /// <summary>Mostrar número de pista en lugar de carátula (vista de álbum).</summary>
    public bool ShowTrackNumbers { get; set; }

    /// <summary>Se invoca en el hilo principal al terminar una recarga.</summary>
    public event Action? Reloaded;

    /// <summary>Se invoca en el hilo principal al llegar una página (las filas visibles se re-vinculan).</summary>
    public event Action? PageArrived;

    /// <summary>Recarga los ids con <see cref="Loader"/>. Cancela una recarga anterior en curso.</summary>
    public async Task ReloadAsync()
    {
        IdLoader? loader = Loader;
        if (loader is null)
        {
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;
        int generation = ++_generation;
        IsLoading = true;
        TrackId[] ids;
        try
        {
            ids = await Task.Run(() => loader(cts.Token), cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // Cualquier fallo deja la lista vacía pero utilizable; antes una excepción no prevista dejaba la
            // vista en «cargando» para siempre.
            Logger.Exception(LogCategory.UI, ex, "Carga de lista de pistas");
            ids = [];
        }

        if (generation != _generation)
        {
            return;
        }

        IsLoading = false;
        SetIds(ids);
        Reloaded?.Invoke();
    }

    /// <summary>Sustituye los ids directamente (p. ej. la cola de reproducción, ya en memoria).</summary>
    public void SetIds(TrackId[] ids, int count = -1)
    {
        _ids = ids ?? [];
        _count = count < 0 ? _ids.Length : Math.Min(count, _ids.Length);
        int pages = (_count + PageSize - 1) / PageSize;
        _pages = new Track?[pages][];
        _subtitles = new string[pages][];
        _titles = new string[pages][];
        _pageStamp = new int[pages];
        _pageLoading = new bool[pages];
        _loadedPages = 0;
        _generation++;
    }

    public TrackId IdAt(int index) => (uint)index < (uint)_count ? _ids[index] : TrackId.None;

    /// <summary>Pista del índice o <c>null</c> si su página aún no llegó (se solicita).</summary>
    public Track? TrackAt(int index)
    {
        if ((uint)index >= (uint)_count)
        {
            return null;
        }

        int page = index / PageSize;
        Track?[]? tracks = _pages[page];
        if (tracks is null)
        {
            RequestPage(page);
            return null;
        }

        _pageStamp[page] = ++_stamp;
        return tracks[index - (page * PageSize)];
    }

    /// <summary>Subtítulo precalculado del índice (cadena vacía si la página no está cargada).</summary>
    public string SubtitleAt(int index)
    {
        if ((uint)index >= (uint)_count)
        {
            return string.Empty;
        }

        int page = index / PageSize;
        string[]? subs = _subtitles[page];
        return subs is null ? string.Empty : subs[index - (page * PageSize)] ?? string.Empty;
    }

    /// <summary>Título precalculado (<see cref="Track.DisplayTitle"/> crea una cadena en cada llamada).</summary>
    public string TitleAt(int index)
    {
        if ((uint)index >= (uint)_count)
        {
            return string.Empty;
        }

        int page = index / PageSize;
        string[]? titles = _titles[page];
        return titles is null ? string.Empty : titles[index - (page * PageSize)] ?? string.Empty;
    }

    public int IndexOf(TrackId id)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_ids[i] == id)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Descarta la página que contiene la pista (metadatos editados, archivo renombrado…).</summary>
    public void Invalidate(TrackId id)
    {
        int index = IndexOf(id);
        if (index >= 0)
        {
            DropPage(index / PageSize);
        }
    }

    /// <summary>Descarta todas las páginas (cambios masivos) manteniendo los ids.</summary>
    public void InvalidateAll()
    {
        for (int p = 0; p < _pages.Length; p++)
        {
            DropPage(p);
        }
    }

    private void DropPage(int page)
    {
        if (_pages[page] is not null)
        {
            _pages[page] = null;
            _subtitles[page] = null;
            _titles[page] = null;
            _loadedPages--;
        }
    }

    private void RequestPage(int page)
    {
        if (_pageLoading[page])
        {
            return;
        }

        _pageLoading[page] = true;
        _ = LoadPageAsync(page, _generation);
    }

    private async Task LoadPageAsync(int page, int generation)
    {
        int start = page * PageSize;
        int length = Math.Min(PageSize, _count - start);
        TrackId[] ids = _ids;
        Track?[] tracks = new Track?[length];
        string[] subtitles = new string[length];
        string[] titles = new string[length];
        try
        {
            await Task.Run(async () =>
            {
                await _repository.GetTracksAsync(ids.AsMemory(start, length), tracks, default).ConfigureAwait(false);
                for (int i = 0; i < length; i++)
                {
                    subtitles[i] = tracks[i] is { } t ? BuildSubtitle(t) : string.Empty;
                    titles[i] = tracks[i]?.DisplayTitle ?? string.Empty;
                }
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.UI, ex, "Carga de página de pistas");
            if (generation == _generation && page < _pageLoading.Length)
            {
                // Se reintentará la próxima vez que esas filas se enlacen. Antes la página fallida se guardaba
                // vacía (o quedaba marcada como «cargando») y sus filas salían en blanco hasta reiniciar.
                _pageLoading[page] = false;
            }

            return;
        }

        if (generation != _generation || page >= _pages.Length)
        {
            return; // la lista cambió mientras tanto
        }

        _pageLoading[page] = false;
        if (_pages[page] is null)
        {
            _loadedPages++;
        }

        _pages[page] = tracks;
        _subtitles[page] = subtitles;
        _titles[page] = titles;
        _pageStamp[page] = ++_stamp;
        EvictIfNeeded(page);
        PageArrived?.Invoke();
    }

    private void EvictIfNeeded(int keep)
    {
        while (_loadedPages > MaxPages)
        {
            int oldest = -1;
            int oldestStamp = int.MaxValue;
            for (int p = 0; p < _pages.Length; p++)
            {
                if (p != keep && _pages[p] is not null && _pageStamp[p] < oldestStamp)
                {
                    oldestStamp = _pageStamp[p];
                    oldest = p;
                }
            }

            if (oldest < 0)
            {
                return;
            }

            DropPage(oldest);
        }
    }

    internal static string BuildSubtitle(Track track)
    {
        string artist = track.Metadata.Artist;
        string album = track.Metadata.Album;
        if (artist.Length == 0)
        {
            return album.Length == 0 ? "Artista desconocido" : album;
        }

        return album.Length == 0 ? artist : string.Concat(artist, " · ", album);
    }

    // ------------------------------------------------------------------ IVirtualListDataSource

    public void Bind(int index, Control row)
    {
        if (row is TrackRow tr)
        {
            Track? track = TrackAt(index);
            tr.Bind(index, track, TitleAt(index), SubtitleAt(index), IdAt(index) == Playing && Playing.IsValid, ShowTrackNumbers);
        }
    }

    public void Unbind(Control row)
    {
        if (row is TrackRow tr)
        {
            tr.Unbind();
        }
    }
}
