using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Playlists manuales e inteligentes: crear, crear inteligente (editor de reglas), importar .m3u8 y
/// abrir el detalle. Se recarga al recibir <see cref="PlaylistChangedEvent"/>.
/// </summary>
public sealed partial class PlaylistsView : PageView, IEventListener<PlaylistChangedEvent>, IVirtualListDataSource<Control>
{
    private readonly VirtualList _list = new() { ItemHeight = 72f };
    private readonly Label _empty = new();
    private IReadOnlyList<Playlist> _playlists = [];
    private string[] _details = [];
    private double _reload = -1;

    public override string Title => "Playlists";

    public override bool KeepAlive => true;

    public int Count => _playlists.Count;

    protected override void Build()
    {
        VBoxContainer root = UiFactory.VBox(8);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        HBoxContainer actions = UiFactory.HBox(8,
            UiFactory.Button("Nueva", NewPlaylist, ThemeNames.AccentButton),
            UiFactory.Button("Inteligente", () => Ui?.Navigation?.Push(new SmartPlaylistEditorView(null))),
            UiFactory.Button("Importar .m3u8", Import));
        var actionsScroll = new TouchScrollContainer
        {
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            HorizontalScrollMode = ScrollContainer.ScrollMode.ShowNever,
            CustomMinimumSize = new Vector2(0, 52),
        };
        actionsScroll.AddChild(actions);
        root.AddChild(UiFactory.Margin(actionsScroll, 12, 8, 12, 0));

        var stack = new Control { SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddChild(stack);
        _list.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stack.AddChild(_list);
        _empty.Text = "Aún no tienes playlists.";
        _empty.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        _empty.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _empty.OffsetLeft = 24;
        _empty.OffsetRight = -24;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _empty.MouseFilter = MouseFilterEnum.Ignore;
        stack.AddChild(_empty);

        _list.Setup(this, static () => new PlaylistRow());
        _list.ItemActivated += Open;
        _list.ItemContextRequested += (index, _) => Open(index);
        Ui?.Events.PlaylistChanged.Subscribe(this);
        _ = ReloadAsync();
    }

    protected override void OnDispose()
    {
        Ui?.Events.PlaylistChanged.Unsubscribe(this);
        NodeLifetime.FreeDetached(_list, _empty);
    }

    public override void _Process(double delta)
    {
        if (_reload > 0)
        {
            _reload -= delta;
            if (_reload <= 0)
            {
                _reload = -1;
                _ = ReloadAsync();
            }
        }
    }

    public async Task ReloadAsync()
    {
        IPlaylistRepository? repo = Ui?.Playlists;
        if (repo is null)
        {
            return;
        }

        (IReadOnlyList<Playlist> items, string[] details) = await Task.Run(async () =>
        {
            IReadOnlyList<Playlist> all = await repo.GetAllAsync(default).ConfigureAwait(false);
            var d = new string[all.Count];
            for (int i = 0; i < d.Length; i++)
            {
                Playlist p = all[i];
                string songs = p.TrackCount == 1 ? "1 canción" : string.Create(CultureInfo.CurrentCulture, $"{p.TrackCount} canciones");
                d[i] = p.Kind == PlaylistKind.Smart ? string.Concat("Inteligente · ", songs) : songs;
            }

            return (all, d);
        }).ConfigureAwait(true);
        _playlists = items;
        _details = details;
        _empty.Visible = items.Count == 0;
        _list.Refresh(keepScroll: true);
    }

    public void Bind(int index, Control row)
    {
        if (row is PlaylistRow r && (uint)index < (uint)_playlists.Count)
        {
            r.Bind(_playlists[index], _details[index]);
        }
    }

    public void Unbind(Control row)
    {
    }

    private void Open(int index)
    {
        if ((uint)index < (uint)_playlists.Count)
        {
            Ui?.Navigation?.Push(new TrackListPage(_playlists[index]));
        }
    }

    private void NewPlaylist()
    {
        UiContext? ui = Ui;
        ui?.Dialogs?.Prompt("Nueva playlist", null, string.Empty, "Nombre", "Crear", name =>
        {
            if (name is not null && ui.Playlists is { } repo)
            {
                _ = CreateAsync(ui, repo, name);
            }
        });
    }

    private static async Task CreateAsync(UiContext ui, IPlaylistRepository repo, string name)
    {
        Result<Playlist> r = await Task.Run(async () => await repo.CreateAsync(name, PlaylistKind.Manual, null, default).ConfigureAwait(false)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? "Playlist creada" : UserMessages.For(r.Error));
    }

    private void Import()
    {
        UiContext? ui = Ui;
        if (ui?.PlaylistInterop is null)
        {
            return;
        }

        string start = ui.Volumes is { } v && v.GetDefaultMusicDirectories().Count > 0 ? v.GetDefaultMusicDirectories()[0] : string.Empty;
        FilePicker.PickFile(this, "Importar playlist", start, ["*.m3u8, *.m3u ; Playlists M3U"], path => _ = ImportAsync(ui, path));
    }

    private static async Task ImportAsync(UiContext ui, string path)
    {
        Result<PlaylistImportResult> r = await Task.Run(() => ui.PlaylistInterop!.ImportM3u8Async(path, null, default)).ConfigureAwait(true);
        if (r.IsSuccess)
        {
            PlaylistImportResult result = r.Value!;
            ui.Toast(string.Create(CultureInfo.CurrentCulture, $"«{result.Playlist.Name}»: {result.MatchedEntries} de {result.TotalEntries} canciones encontradas"));
        }
        else
        {
            ui.Toast(UserMessages.For(r.Error));
        }
    }

    /// <summary>Exporta a .m3u8 con rutas relativas (portable entre dispositivos).</summary>
    public static void Export(UiContext ui, Node owner, Playlist playlist)
    {
        if (ui.PlaylistInterop is null)
        {
            return;
        }

        string start = ui.Volumes is { } v && v.GetDefaultMusicDirectories().Count > 0 ? v.GetDefaultMusicDirectories()[0] : string.Empty;
        string fileName = string.Concat(Utils.Text.PathSanitizer.SanitizeFileName(playlist.Name) ?? "playlist", ".m3u8");
        FilePicker.SaveFile(owner, "Exportar playlist", start, fileName, ["*.m3u8 ; Playlist M3U8"], path => _ = ExportAsync(ui, playlist, path));
    }

    private static async Task ExportAsync(UiContext ui, Playlist playlist, string path)
    {
        Result<int> r = await Task.Run(() => ui.PlaylistInterop!.ExportM3u8Async(playlist.Id, path, true, default)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? string.Create(CultureInfo.CurrentCulture, $"Exportadas {r.Value} canciones") : UserMessages.For(r.Error));
    }

    public void OnEvent(in PlaylistChangedEvent e) => _reload = 0.15;
}

/// <summary>Fila de playlist (icono, nombre, totales).</summary>
public sealed partial class PlaylistRow : ThemedControl, IVirtualRow
{
    private readonly Label _name = new();
    private readonly Label _detail = new();
    private bool _smart;

    public PlaylistRow()
    {
        MouseFilter = MouseFilterEnum.Pass;
        _name.MouseFilter = MouseFilterEnum.Ignore;
        _detail.MouseFilter = MouseFilterEnum.Ignore;
        _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _name.ClipText = true;
        _detail.ClipText = true;
        _detail.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        AddChild(_name);
        AddChild(_detail);
        Resized += () =>
        {
            float cy = Size.Y * 0.5f;
            _name.Position = new Vector2(80, cy - 22);
            _name.Size = new Vector2(Math.Max(0, Size.X - 120), 24);
            _detail.Position = new Vector2(80, cy + 1);
            _detail.Size = new Vector2(Math.Max(0, Size.X - 120), 20);
        };
    }

    public int BoundIndex { get; set; } = -1;

    public bool IsSelected { get; set; }

    public void Bind(Playlist playlist, string detail)
    {
        _smart = playlist.Kind == PlaylistKind.Smart;
        _name.Text = playlist.Name;
        _detail.Text = detail;
        QueueRedraw();
    }

    public override void _Draw()
    {
        float cy = Size.Y * 0.5f;
        if (IsSelected)
        {
            DrawRect(new Rect2(Vector2.Zero, Size), UiPalette.OnBackground with { A = 0.06f });
        }

        DrawCircle(new Vector2(44, cy), 26, UiPalette.SurfaceVariant, true, -1f, true);
        IconPainter.Draw(this, _smart ? IconKind.Smart : IconKind.Playlist, new Rect2(31, cy - 13, 26, 26), _smart ? UiPalette.Accent : UiPalette.Muted);
        IconPainter.Draw(this, IconKind.ChevronRight, new Rect2(Size.X - 36, cy - 10, 20, 20), UiPalette.Muted);
    }
}
