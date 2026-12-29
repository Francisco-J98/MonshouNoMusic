using System;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;

namespace MonshouNoMusic.UI.Views;

/// <summary>Pestañas de la biblioteca.</summary>
public enum LibraryTab : byte
{
    Songs = 0,
    Albums = 1,
    Artists = 2,
    Genres = 3,
    Favorites = 4,

    /// <summary>Carpetas del almacenamiento que contienen canciones (1.1.0).</summary>
    Folders = 5,
}

/// <summary>
/// Biblioteca: canciones, álbumes (rejilla), artistas, géneros y favoritas con búsqueda FTS5
/// (debounce 250 ms), orden configurable, progreso de escaneo y estados vacíos. Las listas son
/// <see cref="VirtualList"/> (pool de filas) alimentadas por <see cref="TrackListSource"/> /
/// <see cref="GroupListSource"/>: 50 000 canciones se desplazan sin asignaciones.
/// </summary>
public sealed partial class LibraryView : PageView,
    IEventListener<LibraryChangedEvent>,
    IEventListener<LibraryScanProgressEvent>
{
    private static readonly (string Label, TrackField Field, SortDirection Direction)[] SortOptions =
    [
        ("Título (A-Z)", TrackField.Title, SortDirection.Ascending),
        ("Artista", TrackField.Artist, SortDirection.Ascending),
        ("Álbum", TrackField.Album, SortDirection.Ascending),
        ("Añadidas recientemente", TrackField.DateAdded, SortDirection.Descending),
        ("Más reproducidas", TrackField.PlayCount, SortDirection.Descending),
        ("Reproducidas recientemente", TrackField.LastPlayed, SortDirection.Descending),
        ("Duración", TrackField.Duration, SortDirection.Descending),
        ("Año", TrackField.Year, SortDirection.Descending),
    ];

    private readonly VirtualList _tracksList = new() { ItemHeight = 64f };
    private readonly VirtualList _groupsList = new();
    private readonly LineEdit _search = new();
    private readonly Label _status = new();
    private readonly ProgressBar _scanBar = new();
    private readonly VBoxContainer _empty = new();
    private readonly Button[] _chips = new Button[6];
    private TrackListSource? _tracks;
    private GroupListSource? _groups;
    private LibraryTab _tab = LibraryTab.Songs;
    private int _sortIndex;
    private double _searchDebounce = -1;
    private double _reloadDebounce = -1;
    private int _nowPlayingVersion = -1;
    private string? _searchText;

    public override string Title => "Biblioteca";

    public override bool KeepAlive => true;

    public LibraryTab Tab => _tab;

    public VirtualList TracksList => _tracksList;

    public VirtualList GroupsList => _groupsList;

    public TrackListSource? Tracks => _tracks;

    /// <summary>Aviso de biblioteca vacía (pruebas de maquetación).</summary>
    internal Control EmptyState => _empty;

    protected override void Build()
    {
        UiContext? ui = Ui;
        VBoxContainer root = UiFactory.VBox(8);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);

        // Búsqueda + orden + aleatorio
        _search.PlaceholderText = "Buscar canciones, artistas, álbumes…";
        _search.ClearButtonEnabled = true;
        _search.CustomMinimumSize = new Vector2(0, 48);
        _search.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _search.TextChanged += _ => _searchDebounce = 0.25;
        _search.TextSubmitted += _ => _searchDebounce = 0.0001;
        HBoxContainer top = UiFactory.HBox(4,
            _search,
            UiFactory.Icon(IconKind.Sort, "Ordenar", ShowSortMenu),
            UiFactory.Icon(IconKind.Shuffle, "Reproducir todo en aleatorio", ShuffleAll));
        root.AddChild(UiFactory.Margin(top, 12, 8, 8, 0));

        // Las pestañas saltan de línea en pantallas estrechas en vez de quedar cortadas por el borde.
        HFlowContainer chips = UiFactory.Flow(8);
        string[] names = ["Canciones", "Álbumes", "Artistas", "Géneros", "Favoritas", "Carpetas"];
        for (int i = 0; i < names.Length; i++)
        {
            int tab = i;
            _chips[i] = UiFactory.Chip(names[i], i == 0, _ => SetTab((LibraryTab)tab));
        }

        foreach (Button chip in _chips)
        {
            chips.AddChild(chip);
        }

        root.AddChild(UiFactory.Margin(chips, 12, 0, 12, 0));

        _scanBar.CustomMinimumSize = new Vector2(0, 4);
        _scanBar.ShowPercentage = false;
        _scanBar.Visible = false;
        root.AddChild(_scanBar);
        _status.ThemeTypeVariation = ThemeNames.CaptionLabel;
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        root.AddChild(UiFactory.Margin(_status, 16, 0, 16, 0));

        var stack = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddChild(stack);
        _tracksList.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _groupsList.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _groupsList.Visible = false;
        stack.AddChild(_tracksList);
        stack.AddChild(_groupsList);

        // Estado vacío: ocupa toda la pila y centra su contenido con márgenes. Antes se anclaba al centro
        // con SetAnchorsPreset(Center) y crecía solo hacia la derecha, así que en un móvil el texto y el
        // botón «Ir a Ajustes» se salían por el borde derecho (S25 Ultra, 1.0.6).
        _empty.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _empty.Alignment = BoxContainer.AlignmentMode.Center;
        _empty.AddThemeConstantOverride(ThemeNames.Separation, 16);
        Label emptyText = UiFactory.Paragraph("Tu biblioteca está vacía.\nAñade carpetas con música en Ajustes → Carpetas.", ThemeNames.SubtitleLabel);
        emptyText.HorizontalAlignment = HorizontalAlignment.Center;
        emptyText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _empty.AddChild(UiFactory.Margin(emptyText, 24, 0, 24, 0));
        Button goSettings = UiFactory.Button("Ir a Ajustes", () => Ui?.Navigation?.ShowSection(Section.Settings), ThemeNames.AccentButton);
        goSettings.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        goSettings.CustomMinimumSize = new Vector2(200, 48);
        _empty.AddChild(goSettings);
        _empty.Visible = false;
        stack.AddChild(_empty);

        if (ui?.Library is null)
        {
            _status.Text = "Biblioteca no disponible";
            return;
        }

        _tracks = new TrackListSource(ui.Library) { Loader = LoadTrackIdsAsync };
        _tracks.Reloaded += OnTracksReloaded;
        _tracks.PageArrived += _tracksList.RebindVisible;
        _tracksList.Setup(_tracks, CreateTrackRow);
        _tracksList.ItemActivated += PlayFrom;
        _tracksList.ItemContextRequested += (index, _) => ShowTrackMenu(index);

        _groups = new GroupListSource(ui.Library, LibraryGroupKind.Album);
        _groups.Reloaded += OnGroupsReloaded;
        _groupsList.ItemActivated += OpenGroup;
        ConfigureGroupsList(LibraryGroupKind.Album);

        ui.Events.LibraryChanged.Subscribe(this);
        ui.Events.ScanProgress.Subscribe(this);
    }

    protected override void OnDispose()
    {
        UiContext? ui = Ui;
        ui?.Events.LibraryChanged.Unsubscribe(this);
        ui?.Events.ScanProgress.Unsubscribe(this);
        NodeLifetime.FreeDetached(_tracksList, _groupsList, _search, _status, _scanBar, _empty);
    }

    protected override void OnShown()
    {
        if (_tracks is not null && _tracks.Count == 0 && !_tracks.IsLoading)
        {
            Reload();
        }
    }

    /// <summary>Recarga la pestaña activa (también lo hace el shell al terminar el arranque).</summary>
    public void Reload()
    {
        if (_tab is LibraryTab.Songs or LibraryTab.Favorites)
        {
            _ = _tracks?.ReloadAsync();
        }
        else if (_groups is not null)
        {
            _groups.SearchText = _searchText;
            _ = _groups.ReloadAsync();
        }
    }

    public void SetTab(LibraryTab tab)
    {
        _tab = tab;
        for (int i = 0; i < _chips.Length; i++)
        {
            _chips[i].SetPressedNoSignal(i == (int)tab);
        }

        bool tracks = tab is LibraryTab.Songs or LibraryTab.Favorites;
        _tracksList.Visible = tracks;
        _groupsList.Visible = !tracks;
        if (!tracks)
        {
            LibraryGroupKind kind = tab switch
            {
                LibraryTab.Artists => LibraryGroupKind.Artist,
                LibraryTab.Genres => LibraryGroupKind.Genre,
                LibraryTab.Folders => LibraryGroupKind.Folder,
                _ => LibraryGroupKind.Album,
            };
            ConfigureGroupsList(kind);
        }
        else
        {
            _tracksList.Refresh(keepScroll: false);
        }

        Reload();
    }

    private void ConfigureGroupsList(LibraryGroupKind kind)
    {
        if (_groups is null)
        {
            return;
        }

        _groups.Kind = kind;
        bool grid = kind == LibraryGroupKind.Album;
        _groupsList.GridMinCellWidth = grid ? 168f : 0f;
        _groupsList.GridExtraHeight = 60f;
        _groupsList.ItemHeight = 64f;
        _groupsList.Setup(_groups, grid ? static () => new GroupCell(tile: true) : static () => new GroupCell(tile: false));
    }

    private Control CreateTrackRow()
    {
        var row = new TrackRow { MoreRequested = (index, _) => ShowTrackMenu(index) };
        return row;
    }

    private Task<TrackId[]> LoadTrackIdsAsync(System.Threading.CancellationToken ct)
    {
        UiContext? ui = Ui;
        var (_, field, direction) = SortOptions[_sortIndex];
        TrackQuery query = TrackQuery.All with
        {
            SearchText = _searchText,
            SortBy = field,
            Direction = direction,
            FavoritesOnly = _tab == LibraryTab.Favorites,
        };
        return LoadIdsAsync(ui!, query, ct);
    }

    internal static async Task<TrackId[]> LoadIdsAsync(UiContext ui, TrackQuery query, System.Threading.CancellationToken ct)
    {
        int count = await ui.Library!.CountTracksAsync(query, ct).ConfigureAwait(false);
        var ids = new TrackId[count];
        int read = count == 0 ? 0 : await ui.Library.QueryTrackIdsAsync(query, 0, ids, ct).ConfigureAwait(false);
        return read == count ? ids : ids[..read];
    }

    private void OnTracksReloaded()
    {
        _tracksList.Refresh(keepScroll: true);
        UpdateStatus();
    }

    private void OnGroupsReloaded()
    {
        _groupsList.Refresh(keepScroll: true);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        int count = _tab is LibraryTab.Songs or LibraryTab.Favorites ? _tracks?.Count ?? 0 : _groups?.Count ?? 0;
        string noun = _tab switch
        {
            LibraryTab.Albums => count == 1 ? "álbum" : "álbumes",
            LibraryTab.Artists => count == 1 ? "artista" : "artistas",
            LibraryTab.Genres => count == 1 ? "género" : "géneros",
            LibraryTab.Folders => count == 1 ? "carpeta" : "carpetas",
            _ => count == 1 ? "canción" : "canciones",
        };
        _status.Text = string.Concat(count.ToString(System.Globalization.CultureInfo.CurrentCulture), " ", noun);
        bool scanning = Ui?.Scanner?.IsScanning == true;
        _empty.Visible = count == 0 && string.IsNullOrEmpty(_searchText) && _tab == LibraryTab.Songs && !scanning;
    }

    public override void _Process(double delta)
    {
        if (_searchDebounce > 0)
        {
            _searchDebounce -= delta;
            if (_searchDebounce <= 0)
            {
                _searchDebounce = -1;
                string text = _search.Text.Trim();
                _searchText = text.Length == 0 ? null : text;
                _tracksList.Refresh(keepScroll: false);
                _groupsList.Refresh(keepScroll: false);
                Reload();
            }
        }

        if (_reloadDebounce > 0)
        {
            _reloadDebounce -= delta;
            if (_reloadDebounce <= 0)
            {
                _reloadDebounce = -1;
                Reload();
            }
        }

        // Resaltado de la pista en curso (comparación de enteros: Zero-GC).
        UiContext? ui = Ui;
        if (ui is not null && _tracks is not null && ui.NowPlaying.Version != _nowPlayingVersion)
        {
            _nowPlayingVersion = ui.NowPlaying.Version;
            _tracks.Playing = ui.NowPlaying.TrackId;
            _tracksList.RebindVisible();
        }
    }

    private void PlayFrom(int index)
    {
        UiContext? ui = Ui;
        if (ui?.Playback is null || _tracks is null || _tracks.Count == 0)
        {
            return;
        }

        ui.Playback.Queue.Shuffle = ShuffleMode.Off;
        ui.Playback.PlayQueue(_tracks.Ids, index);
    }

    private void ShuffleAll()
    {
        UiContext? ui = Ui;
        if (ui?.Playback is null || _tracks is null || _tracks.Count == 0)
        {
            return;
        }

        ui.Playback.Queue.Shuffle = ShuffleMode.On;
        ui.Playback.PlayQueue(_tracks.Ids, Random.Shared.Next(_tracks.Count));
        ui.Toast("Reproducción aleatoria");
    }

    private void ShowTrackMenu(int index)
    {
        Track? track = _tracks?.TrackAt(index);
        if (track is not null)
        {
            TrackActions.ShowMenu(track);
        }
    }

    private void OpenGroup(int index)
    {
        LibraryGroup? group = _groups?.At(index);
        UiContext? ui = Ui;
        if (group is not null && ui is not null)
        {
            TrackActions.OpenGroup(ui, group);
        }
    }

    private void ShowSortMenu()
    {
        UiContext? ui = Ui;
        if (ui?.Dialogs is null)
        {
            return;
        }

        var labels = new string[SortOptions.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            labels[i] = i == _sortIndex ? string.Concat("✓ ", SortOptions[i].Label) : SortOptions[i].Label;
        }

        ui.Dialogs.Choose("Ordenar por", labels, choice =>
        {
            if (choice >= 0 && choice != _sortIndex)
            {
                _sortIndex = choice;
                if (_tab is not (LibraryTab.Songs or LibraryTab.Favorites))
                {
                    SetTab(LibraryTab.Songs);
                }
                else
                {
                    _tracksList.Refresh(keepScroll: false);
                    Reload();
                }
            }
        });
    }

    public void OnEvent(in LibraryChangedEvent e)
    {
        if (e.Kind == LibraryChangeKind.Updated && e.TrackId.IsValid && _tracks is not null)
        {
            _tracks.Invalidate(e.TrackId);
            _tracksList.RebindVisible();
            if (_tab == LibraryTab.Favorites)
            {
                _reloadDebounce = 0.3;
            }

            return;
        }

        // Altas, bajas, movimientos o escaneos masivos: recarga agrupada (máx. 1 cada 0,8 s).
        if (_reloadDebounce < 0)
        {
            _reloadDebounce = 0.8;
        }
    }

    public void OnEvent(in LibraryScanProgressEvent e)
    {
        LibraryScanProgress p = e.Progress;
        bool active = p.Phase is LibraryScanPhase.Enumerating or LibraryScanPhase.ReadingMetadata or LibraryScanPhase.Persisting or LibraryScanPhase.PruningMissing;
        _scanBar.Visible = active;
        if (active)
        {
            _scanBar.MaxValue = 1;
            _scanBar.Value = p.Fraction;
        }
        else
        {
            UpdateStatus();
        }
    }
}
