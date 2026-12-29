using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Theming;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Data;

/// <summary>
/// Fuente de álbumes / artistas / géneros (una consulta agregada en SQLite, en segundo plano).
/// Los textos secundarios ("12 canciones · 48 min") se precalculan al cargar: el binding es Zero-GC.
/// </summary>
public sealed class GroupListSource : IVirtualListDataSource<Control>
{
    private readonly ILibraryRepository _repository;
    private IReadOnlyList<LibraryGroup> _groups = [];
    private string[] _details = [];
    private int _generation;

    public GroupListSource(ILibraryRepository repository, LibraryGroupKind kind)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        Kind = kind;
    }

    public LibraryGroupKind Kind { get; set; }

    public string? SearchText { get; set; }

    public int Count => _groups.Count;

    public event Action? Reloaded;

    public LibraryGroup? At(int index) => (uint)index < (uint)_groups.Count ? _groups[index] : null;

    public async Task ReloadAsync()
    {
        int generation = ++_generation;
        LibraryGroupKind kind = Kind;
        string? search = SearchText;
        IReadOnlyList<LibraryGroup> groups;
        string[] details;
        try
        {
            (groups, details) = await Task.Run(async () =>
            {
                IReadOnlyList<LibraryGroup> g = await _repository.GetGroupsAsync(kind, search, default).ConfigureAwait(false);
                var d = new string[g.Count];
                for (int i = 0; i < d.Length; i++)
                {
                    d[i] = Describe(g[i]);
                }

                return (g, d);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Exception(LogCategory.UI, ex, "Carga de agrupaciones");
            groups = [];
            details = [];
        }

        if (generation != _generation)
        {
            return;
        }

        _groups = groups;
        _details = details;
        Reloaded?.Invoke();
    }

    internal static string Describe(LibraryGroup g)
    {
        string songs = g.TrackCount == 1 ? "1 canción" : string.Create(CultureInfo.InvariantCulture, $"{g.TrackCount} canciones");
        int minutes = (int)Math.Round(g.Duration.TotalMinutes);
        string time = minutes >= 60
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes / 60} h {minutes % 60} min")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes} min");
        if (g.Kind == LibraryGroupKind.Folder)
        {
            // Para carpetas, «Artist» es la ruta que la contiene: distingue dos carpetas con el mismo nombre.
            return g.Artist.Length > 0 ? string.Concat(songs, " · ", g.Artist) : songs;
        }

        return g.Kind == LibraryGroupKind.Album && g.Artist.Length > 0
            ? string.Concat(g.Artist, " · ", songs)
            : string.Concat(songs, " · ", time);
    }

    public void Bind(int index, Control row)
    {
        if (row is GroupCell cell && (uint)index < (uint)_groups.Count)
        {
            LibraryGroup g = _groups[index];
            cell.Bind(index, g, _details[index]);
        }
    }

    public void Unbind(Control row)
    {
        if (row is GroupCell cell)
        {
            cell.Unbind();
        }
    }
}

/// <summary>Celda reciclable de álbum (tesela con carátula) o artista/género (fila con icono).</summary>
public sealed partial class GroupCell : ThemedControl, IVirtualRow
{
    private readonly ArtworkView _art = new() { CornerRadius = 10f };
    private readonly Label _name = new();
    private readonly Label _detail = new();
    private string? _nameText;
    private string? _detailText;
    private LibraryGroupKind _kind;

    public GroupCell(bool tile)
    {
        IsTile = tile;
        MouseFilter = MouseFilterEnum.Pass;
        ClipContents = true;
        foreach (Label l in (ReadOnlySpan<Label>)[_name, _detail])
        {
            l.MouseFilter = MouseFilterEnum.Ignore;
            l.ClipText = true;
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            AddChild(l);
        }

        _detail.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        AddChild(_art);
        Resized += LayoutChildren;
    }

    public bool IsTile { get; }

    public int BoundIndex { get; set; } = -1;

    public bool IsSelected { get; set; }

    public void Bind(int index, LibraryGroup group, string detail)
    {
        BoundIndex = index;
        _kind = group.Kind;
        if (!ReferenceEquals(_nameText, group.Name))
        {
            _nameText = group.Name;
            _name.Text = group.Name;
        }

        if (!ReferenceEquals(_detailText, detail))
        {
            _detailText = detail;
            _detail.Text = detail;
        }

        _art.Visible = IsTile || group.Kind == LibraryGroupKind.Album;
        if (_art.Visible)
        {
            _art.SetArtwork(group.Artwork, group.ArtworkTrack);
        }

        QueueRedraw();
    }

    public void Unbind()
    {
        BoundIndex = -1;
        _art.Clear();
    }

    private void LayoutChildren()
    {
        Vector2 s = Size;
        if (IsTile)
        {
            const float pad = 8f;
            float side = Math.Max(0, s.X - (2 * pad));
            _art.Position = new Vector2(pad, pad);
            _art.Size = new Vector2(side, side);
            _name.Position = new Vector2(pad, pad + side + 4);
            _name.Size = new Vector2(side, 22);
            _detail.Position = new Vector2(pad, pad + side + 26);
            _detail.Size = new Vector2(side, 20);
            return;
        }

        float cy = s.Y * 0.5f;
        _art.Position = new Vector2(16, cy - 24);
        _art.Size = new Vector2(48, 48);
        float x = 16 + 48 + 12;
        _name.Position = new Vector2(x, cy - 22);
        _name.Size = new Vector2(Math.Max(0, s.X - x - 40), 24);
        _detail.Position = new Vector2(x, cy + 1);
        _detail.Size = new Vector2(Math.Max(0, s.X - x - 40), 20);
    }

    public override void _Draw()
    {
        if (IsSelected)
        {
            DrawRect(new Rect2(Vector2.Zero, Size), UiPalette.OnBackground with { A = 0.06f });
        }

        if (!IsTile)
        {
            if (!_art.Visible)
            {
                float cy = Size.Y * 0.5f;
                DrawCircle(new Vector2(40, cy), 24, UiPalette.SurfaceVariant, true, -1f, true);
                IconPainter.Draw(this, _kind switch { LibraryGroupKind.Artist => IconKind.Artist, LibraryGroupKind.Folder => IconKind.Folder, _ => IconKind.Genre }, new Rect2(28, cy - 12, 24, 24), UiPalette.Muted);
            }

            float y = Size.Y * 0.5f;
            IconPainter.Draw(this, IconKind.ChevronRight, new Rect2(Size.X - 36, y - 10, 20, 20), UiPalette.Muted);
        }
    }
}
