using System;
using Godot;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Diálogos modales propios (confirmación, texto, lista de opciones) dibujados dentro del árbol de la UI:
/// heredan tema y escala dp, funcionan igual con ratón y táctil y se cierran con Atrás/Escape.
/// En pantallas estrechas se muestran como hoja inferior (thumb-friendly); en anchas, centrados.
/// </summary>
[GlobalClass]
public sealed partial class DialogHost : Control
{
    private readonly PanelContainer _scrim = new() { ThemeTypeVariation = ThemeNames.ScrimPanel };
    private readonly PanelContainer _sheet = new() { ThemeTypeVariation = ThemeNames.SheetPanel };
    private readonly VBoxContainer _content = new();
    private Action? _cancel;

    public bool IsOpen => Visible;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            NodeLifetime.FreeDetached(_scrim, _sheet, _content);
        }
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        _scrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _scrim.MouseFilter = MouseFilterEnum.Stop;
        _scrim.GuiInput += OnScrimInput;
        AddChild(_scrim);
        _content.AddThemeConstantOverride(ThemeNames.Separation, 12);
        _sheet.AddChild(_content);
        AddChild(_sheet);
        Resized += Layout;
    }

    /// <summary>Confirmación (p. ej. borrar archivo). <paramref name="onResult"/> recibe true si se acepta.</summary>
    public void Confirm(string title, string message, string confirmText, bool danger, Action<bool> onResult)
    {
        Begin(title, () => onResult(false));
        _content.AddChild(UiFactory.Paragraph(message, ThemeNames.SubtitleLabel));
        AddButtons(confirmText, danger ? ThemeNames.DangerButton : ThemeNames.AccentButton, () =>
        {
            Close();
            onResult(true);
        });
        Open();
    }

    /// <summary>Petición de texto (renombrar, nueva playlist…). Devuelve null si se cancela.</summary>
    public void Prompt(string title, string? message, string initial, string placeholder, string confirmText, Action<string?> onResult)
    {
        Begin(title, () => onResult(null));
        if (!string.IsNullOrEmpty(message))
        {
            _content.AddChild(UiFactory.Paragraph(message, ThemeNames.SubtitleLabel));
        }

        var edit = new LineEdit
        {
            Text = initial,
            PlaceholderText = placeholder,
            CustomMinimumSize = new Vector2(0, 48),
            ClearButtonEnabled = true,
            SelectAllOnFocus = true,
        };
        _content.AddChild(edit);
        void Accept()
        {
            string text = edit.Text.Trim();
            if (text.Length == 0)
            {
                return;
            }

            Close();
            onResult(text);
        }

        edit.TextSubmitted += _ => Accept();
        AddButtons(confirmText, ThemeNames.AccentButton, Accept);
        Open();
        edit.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>Lista de acciones (menú contextual táctil). <paramref name="onChoice"/> recibe −1 si se cancela.</summary>
    public void Choose(string title, ReadOnlySpan<string> options, Action<int> onChoice, int dangerIndex = -1)
    {
        Begin(title, () => onChoice(-1));
        var list = new VBoxContainer();
        list.AddThemeConstantOverride(ThemeNames.Separation, 2);
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            Button b = UiFactory.Button(options[i], () =>
            {
                Close();
                onChoice(index);
            }, ThemeNames.FlatButton);
            b.Alignment = HorizontalAlignment.Left;
            if (i == dangerIndex)
            {
                b.AddThemeColorOverride(ThemeNames.FontColor, new Color(0xE5484DFF));
            }

            list.AddChild(b);
        }

        if (options.Length > 7)
        {
            ScrollContainer scroll = UiFactory.Scroll(list);
            scroll.CustomMinimumSize = new Vector2(0, Math.Min(420, Size.Y * 0.6f));
            _content.AddChild(scroll);
        }
        else
        {
            _content.AddChild(list);
        }

        _content.AddChild(UiFactory.Button("Cancelar", Cancel, ThemeNames.FlatButton));
        Open();
    }

    /// <summary>Contenido arbitrario (selector de color, etc.). Se cierra con <see cref="Close"/> o Atrás.</summary>
    public void Custom(string title, Control body, Action? onCancel = null)
    {
        Begin(title, onCancel ?? (() => { }));
        _content.AddChild(body);
        Open();
    }

    public void Cancel()
    {
        if (!Visible)
        {
            return;
        }

        Action? cancel = _cancel;
        Close();
        cancel?.Invoke();
    }

    public void Close()
    {
        Visible = false;
        _cancel = null;
        UiFactory.ClearChildren(_content);
    }

    private void Begin(string title, Action cancel)
    {
        if (Visible)
        {
            Cancel();
        }

        UiFactory.ClearChildren(_content);
        _cancel = cancel;
        _content.AddChild(UiFactory.Label(title, ThemeNames.TitleLabel));
    }

    private void AddButtons(string confirmText, StringName confirmVariation, Action onConfirm)
    {
        HBoxContainer row = UiFactory.HBox(8, UiFactory.Spacer(),
            UiFactory.Button("Cancelar", Cancel, ThemeNames.FlatButton),
            UiFactory.Button(confirmText, onConfirm, confirmVariation));
        _content.AddChild(row);
    }

    private void Open()
    {
        Visible = true;
        MoveToFront();
        Layout();
    }

    private void Layout()
    {
        if (!Visible)
        {
            return;
        }

        bool narrow = Size.X < 600f;
        float width = narrow ? Size.X : Math.Min(480f, Size.X - 48f);
        _sheet.Size = new Vector2(width, 0);
        _sheet.ResetSize();
        _sheet.Size = new Vector2(width, Math.Min(_sheet.Size.Y, Size.Y - 32f));
        _sheet.Position = narrow
            ? new Vector2(0, Size.Y - _sheet.Size.Y)
            : new Vector2((Size.X - width) * 0.5f, (Size.Y - _sheet.Size.Y) * 0.5f);
        CallDeferred(MethodName.LayoutDeferred);
    }

    private void LayoutDeferred()
    {
        // Segunda pasada: los contenedores ya calcularon su tamaño mínimo real.
        bool narrow = Size.X < 600f;
        float width = _sheet.Size.X;
        float height = Math.Min(_sheet.GetCombinedMinimumSize().Y, Size.Y - 32f);
        _sheet.Size = new Vector2(width, height);
        _sheet.Position = narrow
            ? new Vector2(0, Size.Y - height)
            : new Vector2((Size.X - width) * 0.5f, (Size.Y - height) * 0.5f);
    }

    private void OnScrimInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left })
        {
            Cancel();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Visible && @event.IsActionPressed(UiActions.Cancel))
        {
            Cancel();
            GetViewport().SetInputAsHandled();
        }
    }
}

/// <summary>Acciones de entrada cacheadas como <see cref="StringName"/>.</summary>
public static class UiActions
{
    public static readonly StringName Cancel = "ui_cancel";
    public static readonly StringName Accept = "ui_accept";
}
