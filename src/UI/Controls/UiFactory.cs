using System;
using Godot;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Atajos para construir jerarquías de controles desde código (las vistas se componen en <c>_Ready</c>;
/// sus escenas <c>.tscn</c> declaran el nodo raíz con su script). No se usa en hot-paths.
/// </summary>
public static class UiFactory
{
    public static Label Label(string text, StringName? variation = null, bool ellipsis = true)
    {
        var label = new Label
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        if (variation is not null)
        {
            label.ThemeTypeVariation = variation;
        }

        if (ellipsis)
        {
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.ClipText = true;
        }

        return label;
    }

    public static Label Paragraph(string text, StringName? variation = null)
    {
        Label label = Label(text, variation, ellipsis: false);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }

    public static Button Button(string text, Action onPressed, StringName? variation = null)
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 48),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.All,
        };
        if (variation is not null)
        {
            button.ThemeTypeVariation = variation;
        }

        button.Pressed += onPressed;
        return button;
    }

    public static Button Chip(string text, bool toggled, Action<bool> onToggled)
    {
        var chip = new Button
        {
            Text = text,
            ToggleMode = true,
            ButtonPressed = toggled,
            ThemeTypeVariation = ThemeNames.ChipButton,
            CustomMinimumSize = new Vector2(0, 40),
            FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        chip.Toggled += on => onToggled(on);
        return chip;
    }

    public static IconButton Icon(IconKind icon, string tooltip, Action onPressed, float size = 48f)
    {
        var button = new IconButton(icon, tooltip, size);
        button.Pressed += onPressed;
        return button;
    }

    public static HBoxContainer HBox(int separation = 8, params ReadOnlySpan<Control> children)
    {
        var box = new HBoxContainer();
        box.AddThemeConstantOverride(ThemeNames.Separation, separation);
        foreach (Control c in children)
        {
            box.AddChild(c);
        }

        return box;
    }

    /// <summary>Fila que salta de línea cuando no cabe (chips, acciones): nunca ensancha la página.</summary>
    public static HFlowContainer Flow(int separation = 8, params ReadOnlySpan<Control> children)
    {
        var flow = new HFlowContainer();
        flow.AddThemeConstantOverride(ThemeNames.HSeparation, separation);
        flow.AddThemeConstantOverride(ThemeNames.VSeparation, separation);
        foreach (Control c in children)
        {
            flow.AddChild(c);
        }

        return flow;
    }

    public static VBoxContainer VBox(int separation = 8, params ReadOnlySpan<Control> children)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride(ThemeNames.Separation, separation);
        foreach (Control c in children)
        {
            box.AddChild(c);
        }

        return box;
    }

    public static Control Spacer(bool horizontal = true)
    {
        var spacer = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        if (horizontal)
        {
            spacer.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }
        else
        {
            spacer.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        }

        return spacer;
    }

    public static MarginContainer Margin(Control child, int left, int top, int right, int bottom)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride(ThemeNames.MarginLeft, left);
        margin.AddThemeConstantOverride(ThemeNames.MarginTop, top);
        margin.AddThemeConstantOverride(ThemeNames.MarginRight, right);
        margin.AddThemeConstantOverride(ThemeNames.MarginBottom, bottom);
        margin.AddChild(child);
        return margin;
    }

    public static MarginContainer Margin(Control child, int all) => Margin(child, all, all, all, all);

    public static PanelContainer Panel(Control child, StringName variation)
    {
        var panel = new PanelContainer { ThemeTypeVariation = variation };
        panel.AddChild(child);
        return panel;
    }

    public static TouchScrollContainer Scroll(Control content)
    {
        var scroll = new TouchScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(content);
        return scroll;
    }

    public static HSeparator Separator() => new();

    public static T Expand<T>(T control, bool horizontal = true, bool vertical = false) where T : Control
    {
        if (horizontal)
        {
            control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }

        if (vertical)
        {
            control.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        }

        return control;
    }

    /// <summary>Fila de ajuste: etiqueta (+ descripción) a la izquierda y control a la derecha.</summary>
    public static Control SettingRow(string title, string? description, Control trailing)
    {
        VBoxContainer texts = VBox(2, Paragraph(title));
        if (!string.IsNullOrEmpty(description))
        {
            texts.AddChild(Paragraph(description, ThemeNames.CaptionLabel));
        }

        texts.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        trailing.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        HBoxContainer row = HBox(12, texts, trailing);
        row.CustomMinimumSize = new Vector2(0, 56);
        return row;
    }

    public static void ClearChildren(Node node)
    {
        for (int i = node.GetChildCount() - 1; i >= 0; i--)
        {
            Node child = node.GetChild(i);
            node.RemoveChild(child);
            child.QueueFree();
        }
    }
}
