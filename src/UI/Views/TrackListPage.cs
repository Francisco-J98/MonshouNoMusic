using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using LogCategory = MonshouNoMusic.Core.Logging.LogCategory;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Detalle de álbum, artista, género o playlist: cabecera (carátula, título, totales, Reproducir /
/// Aleatorio / opciones) y lista virtualizada de pistas. En playlists añade renombrar, exportar .m3u8,
/// editar reglas (inteligentes), eliminar y "Quitar de la playlist" en el menú de cada pista.
/// </summary>
public sealed partial class TrackListPage : PageView,
    IEventListener<PlaylistChangedEvent>,
    IEventListener<LibraryChangedEvent>
{
    private readonly LibraryGroup? _group;
    private Playlist? _playlist;
    private readonly VirtualList _list = new() { ItemHeight = 64f };
    private readonly ArtworkView _art = new() { CornerRadius = 12f };
    private readonly Label _title = new();
    private readonly Label _emptyNote = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Label _detail = new();
    private TrackListSource? _source;
    private int _nowPlayingVersion = -1;
    private double _reload = -1;

    public TrackListPage(LibraryGroup group)
    {
        _group = group;
    }

    public TrackListPage(Playlist playlist)
    {
        _playlist = playlist;
    }

    public override string Title => _playlist?.Name ?? _group?.Name ?? string.Empty;

    public VirtualList List => _list;

    public TrackListSource? Source => _source;

    protected override void Build()
    {
        UiContext? ui = Ui;
        VBoxContainer root = UiFactory.VBox(8);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);

        _art.CustomMinimumSize = new Vector2(112, 112);
        _title.ThemeTypeVariation = ThemeNames.TitleLabel;
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _title.ClipText = true;
        _title.Text = Title;
        _detail.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        _detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _detail.ClipText = true;

        HFlowContainer actions = UiFactory.Flow(8,
            UiFactory.Button("Reproducir", () => Play(shuffle: false), ThemeNames.AccentButton),
            UiFactory.Icon(IconKind.Shuffle, "Aleatorio", () => Play(shuffle: true)),
            UiFactory.Icon(IconKind.Queue, "Añadir todo a la cola", EnqueueAll));
        if (_playlist is not null)
        {
            actions.AddChild(UiFactory.Icon(IconKind.More, "Opciones de la playlist", ShowPlaylistMenu));
        }
        else
        {
            actions.AddChild(UiFactory.Icon(IconKind.Playlist, "Añadir todo a una playlist", AddAllToPlaylist));
        }

        VBoxContainer texts = UiFactory.VBox(4, _title, _detail, actions);
        texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        texts.Alignment = BoxContainer.AlignmentMode.Center;
        bool showArt = _group?.Kind is not (LibraryGroupKind.Genre or LibraryGroupKind.Folder);
        _art.Visible = showArt;
        root.AddChild(UiFactory.Margin(UiFactory.HBox(16, _art, texts), 16, 8, 16, 4));
        if (_group is not null)
        {
            _art.SetArtwork(_group.Artwork, _group.ArtworkTrack);
        }

        _list.SizeFlagsVertical = SizeFlags.ExpandFill;
        root.AddChild(_list);
        _emptyNote.Visible = false;
        root.AddChild(UiFactory.Margin(_emptyNote, 24, 0, 24, 24));
        if (ui?.Library is null)
        {
            return;
        }

        _source = new TrackListSource(ui.Library)
        {
            Loader = LoadIdsAsync,
            ShowTrackNumbers = _group?.Kind == LibraryGroupKind.Album,
        };
        _source.Reloaded += OnReloaded;
        _source.PageArrived += _list.RebindVisible;
        _list.Setup(_source, () => new TrackRow { MoreRequested = (i, _) => ShowTrackMenu(i) });
        _list.ItemActivated += index => PlayFrom(index, shuffle: false);
        _list.ItemContextRequested += (index, _) => ShowTrackMenu(index);
        ui.Events.PlaylistChanged.Subscribe(this);
        ui.Events.LibraryChanged.Subscribe(this);
        _ = _source.ReloadAsync();
    }

    protected override void OnDispose()
    {
        Ui?.Events.PlaylistChanged.Unsubscribe(this);
        Ui?.Events.LibraryChanged.Unsubscribe(this);
        NodeLifetime.FreeDetached(_list, _art, _title, _detail, _emptyNote);
    }

    private async Task<TrackId[]> LoadIdsAsync(CancellationToken ct)
    {
        UiContext ui = Ui!;
        if (_playlist is not null && ui.Playlists is { } repo)
        {
            int count = await repo.CountTracksAsync(_playlist.Id, ct).ConfigureAwait(false);
            var ids = new TrackId[count];
            int read = count == 0 ? 0 : await repo.GetTrackIdsAsync(_playlist.Id, 0, ids, ct).ConfigureAwait(false);
            return read == count ? ids : ids[..read];
        }

        if (_group is null)
        {
            return [];
        }

        TrackId[] result = await LibraryView.LoadIdsAsync(ui, _group.ToQuery(), ct).ConfigureAwait(false);
        if (result.Length == 0 && _group.Kind == LibraryGroupKind.Album && _group.Artist.Length > 0)
        {
            // Red de seguridad: si el artista del grupo no casa con ninguna pista (etiquetas mixtas de
            // artista/artista del álbum), se muestra el álbum completo en lugar de una página vacía.
            Logger.Warning(LogCategory.UI, "Álbum sin pistas con filtro de artista; se muestra sin filtrar");
            result = await LibraryView.LoadIdsAsync(ui, _group.ToQuery() with { ArtistFilter = null }, ct).ConfigureAwait(false);
        }

        // Rastro para «Copiar diagnóstico» (el informe incluye las últimas líneas del registro).
        Logger.Info(LogCategory.UI, $"Abrir {_group.Kind}: «{_group.Name}» / «{_group.Artist}» (grupo: {_group.TrackCount} pistas) → {result.Length} pistas");
        return result;
    }

    private void OnReloaded()
    {
        _list.Refresh(keepScroll: true);
        int count = _source?.Count ?? 0;
        _emptyNote.Visible = count == 0;
        if (count == 0)
        {
            _emptyNote.Text = _group is null
                ? "Esta playlist está vacía."
                : string.Concat("No se encontraron canciones para «", _group.Name, "». Si debería tener canciones, usa «Copiar diagnóstico» en Ajustes y envíalo.");
        }

        string songs = count == 1 ? "1 canción" : string.Concat(count.ToString(System.Globalization.CultureInfo.CurrentCulture), " canciones");
        if (_group is { Kind: LibraryGroupKind.Album } g && g.Artist.Length > 0)
        {
            _detail.Text = string.Concat(g.Artist, " · ", songs);
        }
        else if (_playlist is { Kind: PlaylistKind.Smart })
        {
            _detail.Text = string.Concat("Playlist inteligente · ", songs);
        }
        else
        {
            _detail.Text = songs;
        }

        if (_playlist is not null && count > 0)
        {
            _ = LoadPlaylistArtworkAsync(_source!.IdAt(0));
        }
    }

    /// <summary>La carátula de una playlist es la de su primera pista con imagen.</summary>
    private async Task LoadPlaylistArtworkAsync(TrackId first)
    {
        UiContext? ui = Ui;
        if (ui?.Library is null)
        {
            return;
        }

        Track? track = await Task.Run(async () => await ui.Library.GetTrackAsync(first, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (track is not null && IsInstanceValid(this))
        {
            _art.SetArtwork(track.Artwork, track.Id);
        }
    }

    public override void _Process(double delta)
    {
        UiContext? ui = Ui;
        if (ui is not null && _source is not null && ui.NowPlaying.Version != _nowPlayingVersion)
        {
            _nowPlayingVersion = ui.NowPlaying.Version;
            _source.Playing = ui.NowPlaying.TrackId;
            _list.RebindVisible();
        }

        if (_reload > 0)
        {
            _reload -= delta;
            if (_reload <= 0)
            {
                _reload = -1;
                _ = _source?.ReloadAsync();
            }
        }
    }

    private void Play(bool shuffle)
    {
        if (_source is null || _source.Count == 0)
        {
            return;
        }

        PlayFrom(shuffle ? Random.Shared.Next(_source.Count) : 0, shuffle);
    }

    private void PlayFrom(int index, bool shuffle)
    {
        UiContext? ui = Ui;
        if (ui?.Playback is null || _source is null || _source.Count == 0)
        {
            return;
        }

        ui.Playback.Queue.Shuffle = shuffle ? ShuffleMode.On : ShuffleMode.Off;
        ui.Playback.PlayQueue(_source.Ids, index);
    }

    private void EnqueueAll()
    {
        UiContext? ui = Ui;
        if (ui?.Playback is null || _source is null || _source.Count == 0)
        {
            return;
        }

        if (ui.Playback.Queue.Count == 0)
        {
            ui.Playback.PlayQueue(_source.Ids, 0);
            return;
        }

        ui.Playback.Queue.Enqueue(_source.Ids);
        TrackActions.PublishQueue(ui);
        ui.Toast("Añadido a la cola");
    }

    private void AddAllToPlaylist()
    {
        UiContext? ui = Ui;
        if (ui is not null && _source is { Count: > 0 })
        {
            _ = TrackActions.AddToPlaylistAsync(ui, _source.Ids.ToArray());
        }
    }

    private void ShowTrackMenu(int index)
    {
        Track? track = _source?.TrackAt(index);
        if (track is null)
        {
            return;
        }

        TrackMenuContext context = _playlist is { Kind: PlaylistKind.Manual } p
            ? new TrackMenuContext(p.Id, index)
            : TrackMenuContext.None;
        TrackActions.ShowMenu(track, context);
    }

    private void ShowPlaylistMenu()
    {
        UiContext? ui = Ui;
        Playlist? playlist = _playlist;
        if (ui?.Dialogs is null || playlist is null)
        {
            return;
        }

        bool smart = playlist.Kind == PlaylistKind.Smart;
        string[] options = smart
            ? ["Renombrar…", "Editar reglas…", "Exportar a .m3u8…", "Eliminar playlist"]
            : ["Renombrar…", "Exportar a .m3u8…", "Eliminar playlist"];
        ui.Dialogs.Choose(playlist.Name, options, choice =>
        {
            string? action = choice < 0 ? null : options[choice];
            switch (action)
            {
                case "Renombrar…":
                    ui.Dialogs.Prompt("Renombrar playlist", null, playlist.Name, "Nombre", "Guardar", name =>
                    {
                        if (name is not null)
                        {
                            _ = RenameAsync(ui, playlist, name);
                        }
                    });
                    break;
                case "Editar reglas…":
                    ui.Navigation?.Push(new SmartPlaylistEditorView(playlist));
                    break;
                case "Exportar a .m3u8…":
                    PlaylistsView.Export(ui, this, playlist);
                    break;
                case "Eliminar playlist":
                    ui.Dialogs.Confirm("¿Eliminar playlist?", "Las canciones no se borran del dispositivo.", "Eliminar", true, ok =>
                    {
                        if (ok)
                        {
                            _ = DeleteAsync(ui, playlist);
                        }
                    });
                    break;
            }
        }, options.Length - 1);
    }

    private async Task RenameAsync(UiContext ui, Playlist playlist, string name)
    {
        Result r = await Task.Run(async () => await ui.Playlists!.RenameAsync(playlist.Id, name, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (r.IsSuccess)
        {
            _playlist = playlist with { Name = name };
            _title.Text = name;
        }

        ui.Toast(r.IsSuccess ? "Playlist renombrada" : UserMessages.For(r.Error));
    }

    private static async Task DeleteAsync(UiContext ui, Playlist playlist)
    {
        Result r = await Task.Run(async () => await ui.Playlists!.DeleteAsync(playlist.Id, default).ConfigureAwait(false)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? "Playlist eliminada" : UserMessages.For(r.Error));
        if (r.IsSuccess)
        {
            ui.Navigation?.Back();
        }
    }

    public void OnEvent(in PlaylistChangedEvent e)
    {
        if (_playlist is not null && (e.PlaylistId == _playlist.Id || e.Kind == PlaylistChangeKind.Bulk) &&
            e.Kind is PlaylistChangeKind.ContentChanged or PlaylistChangeKind.RulesChanged or PlaylistChangeKind.Bulk)
        {
            _reload = 0.2;
        }
    }

    public void OnEvent(in LibraryChangedEvent e)
    {
        if (e.Kind == LibraryChangeKind.Updated && e.TrackId.IsValid)
        {
            _source?.Invalidate(e.TrackId);
            _list.RebindVisible();
        }
        else
        {
            _reload = 0.6;
        }
    }
}
