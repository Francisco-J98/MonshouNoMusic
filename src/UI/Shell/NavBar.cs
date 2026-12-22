using System;
using Godot;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Shell;

/// <summary>Variante visual de la navegación según el layout.</summary>
public enum NavBarStyle : byte
{
    /// <summary>Barra inferior (vertical, teléfono).</summary>
    Bottom = 0,

    /// <summary>Riel lateral de iconos (teléfono apaisado).</summary>
    Rail = 1,

    /// <summary>Barra lateral con etiquetas (desktop / tablet).</summary>
    Sidebar = 2,
}

/// <summary>
/// Navegación principal adaptativa (barra inferior, riel o barra lateral) con objetivos ≥ 48 dp y la
/// sección activa resaltada en el color de acento.
/// </summary>
public sealed partial class NavBar : PanelContainer
{
    private static readonly (Section Section, IconKind Icon, string Label, bool InBottom)[] Items =
    [
        (Section.Library, IconKind.Library, "Biblioteca", true),
        (Section.Playlists, IconKind.Playlist, "Playlists", true),
        (Section.Queue, IconKind.Queue, "Cola", true),
        (Section.Lyrics, IconKind.Lyrics, "Letra", false),
        (Section.Visualizer, IconKind.Visualizer, "Visualizador", false),
        (Section.Equalizer, IconKind.Equalizer, "Ecualizador", false),
        (Section.Settings, IconKind.Settings, "Ajustes", true),
    ];

    private readonly NavItem[] _items = new NavItem[Items.Length];
    private BoxContainer? _box;
    private TouchScrollContainer? _scroll;
    private NavBarStyle _style = (NavBarStyle)255;

    public event Action<Section>? SectionSelected;

    public NavBar()
    {
        ThemeTypeVariation = ThemeNames.BarPanel;
        for (int i = 0; i < Items.Length; i++)
        {
            Section section = Items[i].Section;
            var item = new NavItem(Items[i].Icon, Items[i].Label);
            item.Pressed += () => SectionSelected?.Invoke(section);
            _items[i] = item;
        }
    }

    public NavBarStyle Style
    {
        get => _style;
        set
        {
            if (value == _style)
            {
                return;
            }

            _style = value;
            Rebuild();
        }
    }

    /// <summary>Ancho (dp) a partir del cual la barra inferior muestra las 7 secciones (tablets, móviles grandes).</summary>
    public const float BottomAllItemsMinWidth = 480f;

    public override void _Ready() => Resized += UpdateBottomItems;

    /// <summary>
    /// Barra inferior: en pantallas estrechas solo las 4 secciones principales (Letra, Visualizador y
    /// Ecualizador quedan en el reproductor); con ancho suficiente, todas.
    /// </summary>
    private void UpdateBottomItems()
    {
        bool wide = _style != NavBarStyle.Bottom || Size.X >= BottomAllItemsMinWidth;
        for (int i = 0; i < Items.Length; i++)
        {
            bool visible = wide || Items[i].InBottom;
            if (_items[i].Visible != visible)
            {
                _items[i].Visible = visible;
            }
        }
    }

    public void SetCurrent(Section section)
    {
        for (int i = 0; i < Items.Length; i++)
        {
            _items[i].Selected = Items[i].Section == section;
        }
    }

    private void Rebuild()
    {
        if (_box is not null)
        {
            foreach (NavItem item in _items)
            {
                if (item.GetParent() == _box)
                {
                    _box.RemoveChild(item);
                }
            }

            _box.GetParent()?.RemoveChild(_box);
            _box.QueueFree();
        }

        if (_scroll is not null)
        {
            RemoveChild(_scroll);
            _scroll.QueueFree();
            _scroll = null;
        }

        bool vertical = _style != NavBarStyle.Bottom;
        _box = vertical ? new VBoxContainer() : new HBoxContainer();
        _box.AddThemeConstantOverride(ThemeNames.Separation, vertical ? 4 : 0);
        if (vertical)
        {
            // Riel/barra lateral desplazable: en un teléfono apaisado (≈ 360 dp de alto) las 7 secciones
            // no caben y «Ajustes» quedaba fuera de la pantalla sin forma de alcanzarla.
            _box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _scroll = new TouchScrollContainer
            {
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever,
                FollowFocus = true,
            };
            _scroll.AddChild(_box);
            AddChild(_scroll);
        }
        else
        {
            AddChild(_box);
        }

        for (int i = 0; i < Items.Length; i++)
        {
            NavItem item = _items[i];
            bool include = true;
            item.ShowLabel = _style != NavBarStyle.Rail;
            item.Horizontal = _style == NavBarStyle.Sidebar;
            item.SizeFlagsHorizontal = _style == NavBarStyle.Bottom ? SizeFlags.ExpandFill : SizeFlags.Fill;
            item.CustomMinimumSize = _style switch
            {
                NavBarStyle.Bottom => new Vector2(64, 64),
                NavBarStyle.Rail => new Vector2(72, 52),
                _ => new Vector2(220, 48),
            };
            if (include)
            {
                _box.AddChild(item);
            }
        }

        UpdateBottomItems();
        CustomMinimumSize = _style switch
        {
            NavBarStyle.Bottom => new Vector2(0, 64),
            NavBarStyle.Rail => new Vector2(72, 0),
            _ => new Vector2(236, 0),
        };
    }

    public override void _Notification(int what)
    {
        // Los items que el estilo actual no muestra no tienen padre: se liberan con la barra.
        // (No en _ExitTree: la barra sale del árbol en cada cambio de layout y se reutiliza.)
        if (what == NotificationPredelete)
        {
            foreach (NavItem item in _items)
            {
                NodeLifetime.FreeDetached(item);
            }
        }
    }
}

/// <summary>Elemento de navegación (icono + etiqueta opcional) dibujado a mano.</summary>
public sealed partial class NavItem : Button
{
    private readonly IconKind _icon;
    private readonly string _label;
    private bool _selected;
    private int _revision = -1;

    public NavItem(IconKind icon, string label)
    {
        _icon = icon;
        _label = label;
        TooltipText = label;
        ThemeTypeVariation = ThemeNames.FlatButton;
        FocusMode = FocusModeEnum.All;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    public bool ShowLabel { get; set; } = true;

    public bool Horizontal { get; set; }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected != value)
            {
                _selected = value;
                QueueRedraw();
            }
        }
    }

    public override void _Process(double delta)
    {
        if (UiPalette.Revision != _revision)
        {
            _revision = UiPalette.Revision;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        Color color = _selected ? UiPalette.Accent : UiPalette.Muted;
        Font font = GetThemeDefaultFont();
        int fontSize = GetThemeDefaultFontSize();
        if (Horizontal)
        {
            if (_selected)
            {
                RoundedPainter.Fill(this, new Rect2(8, 4, Size.X - 16, Size.Y - 8), UiPalette.Accent with { A = 0.16f }, 12f);
            }

            IconPainter.Draw(this, _icon, new Rect2(16, (Size.Y - 24) * 0.5f, 24, 24), color);
            DrawString(font, new Vector2(56, (Size.Y * 0.5f) + (fontSize * 0.35f)), _label, HorizontalAlignment.Left, Size.X - 64, fontSize, _selected ? UiPalette.OnBackground : UiPalette.Muted);
            return;
        }

        float iconY = ShowLabel ? 10f : (Size.Y - 24) * 0.5f;
        if (_selected)
        {
            RoundedPainter.Fill(this, new Rect2((Size.X * 0.5f) - 30, iconY - 4, 60, 32), UiPalette.Accent with { A = 0.2f }, 16f);
        }

        IconPainter.Draw(this, _icon, new Rect2((Size.X - 24) * 0.5f, iconY, 24, 24), color);
        if (ShowLabel)
        {
            int small = Math.Max(10, fontSize - 4);
            DrawString(font, new Vector2(0, iconY + 24 + 18), _label, HorizontalAlignment.Center, Size.X, small, color);
        }
    }
}
