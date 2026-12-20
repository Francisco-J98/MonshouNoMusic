using System;
using Godot;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Shell;

/// <summary>Barra superior (56 dp): atrás, título de la página y acciones propias de la página.</summary>
public sealed partial class TopBar : PanelContainer
{
    private readonly IconButton _back = new(IconKind.Back, "Atrás");
    private readonly Label _title = new() { ThemeTypeVariation = ThemeNames.TitleLabel };
    private readonly HBoxContainer _actions = new();

    private static readonly StringName MarginLeft = "margin_left";

    private readonly MarginContainer _margin;

    public event Action? BackPressed;

    public TopBar()
    {
        ThemeTypeVariation = ThemeNames.BackgroundPanel;
        CustomMinimumSize = new Vector2(0, 56);
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _title.ClipText = true;
        _title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _back.Pressed += () => BackPressed?.Invoke();
        HBoxContainer row = UiFactory.HBox(4, _back, _title, _actions);
        _margin = UiFactory.Margin(row, 16, 4, 8, 4);
        AddChild(_margin);
    }

    public void Set(string title, bool canGoBack, Control? actions)
    {
        _title.Text = title;
        _back.Visible = canGoBack;
        // Sin botón atrás el título se alinea con el contenido (16 dp); con él, el icono ocupa ese hueco.
        _margin.AddThemeConstantOverride(MarginLeft, canGoBack ? 4 : 16);
        for (int i = _actions.GetChildCount() - 1; i >= 0; i--)
        {
            _actions.RemoveChild(_actions.GetChild(i));
        }

        if (actions is not null)
        {
            if (actions.GetParent() is Node parent)
            {
                parent.RemoveChild(actions);
            }

            _actions.AddChild(actions);
        }
    }
}
