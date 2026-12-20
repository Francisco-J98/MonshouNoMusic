using Godot;

namespace MonshouNoMusic.UI.Theming;

/// <summary>
/// <see cref="StringName"/> cacheados de tipos y elementos de tema. Pasar <c>string</c> a las APIs de
/// tema crea un <see cref="StringName"/> nativo en cada llamada; durante las transiciones de acento
/// (cada frame) eso sería basura, así que todos se crean una sola vez aquí.
/// </summary>
public static class ThemeNames
{
    // ---- Tipos de control
    public static readonly StringName Control = "Control";
    public static readonly StringName Label = "Label";
    public static readonly StringName Button = "Button";
    public static readonly StringName LinkButton = "LinkButton";
    public static readonly StringName MenuButton = "MenuButton";
    public static readonly StringName OptionButton = "OptionButton";
    public static readonly StringName CheckBox = "CheckBox";
    public static readonly StringName CheckButton = "CheckButton";
    public static readonly StringName LineEdit = "LineEdit";
    public static readonly StringName TextEdit = "TextEdit";
    public static readonly StringName Panel = "Panel";
    public static readonly StringName PanelContainer = "PanelContainer";
    public static readonly StringName PopupPanel = "PopupPanel";
    public static readonly StringName PopupMenu = "PopupMenu";
    public static readonly StringName AcceptDialog = "AcceptDialog";
    public static readonly StringName Window = "Window";
    public static readonly StringName TooltipPanel = "TooltipPanel";
    public static readonly StringName TooltipLabel = "TooltipLabel";
    public static readonly StringName HSlider = "HSlider";
    public static readonly StringName VSlider = "VSlider";
    public static readonly StringName VScrollBar = "VScrollBar";
    public static readonly StringName HScrollBar = "HScrollBar";
    public static readonly StringName ScrollContainer = "ScrollContainer";
    public static readonly StringName ProgressBar = "ProgressBar";
    public static readonly StringName ItemList = "ItemList";
    public static readonly StringName Tree = "Tree";
    public static readonly StringName FileDialog = "FileDialog";
    public static readonly StringName ColorPickerButton = "ColorPickerButton";
    public static readonly StringName HSeparator = "HSeparator";
    public static readonly StringName VSeparator = "VSeparator";
    public static readonly StringName SpinBox = "SpinBox";
    public static readonly StringName BoxContainer = "BoxContainer";
    public static readonly StringName VBoxContainer = "VBoxContainer";
    public static readonly StringName HBoxContainer = "HBoxContainer";
    public static readonly StringName GridContainer = "GridContainer";
    public static readonly StringName MarginContainer = "MarginContainer";

    // ---- Variaciones propias (Theme.SetTypeVariation)
    public static readonly StringName TitleLabel = "TitleLabel";
    public static readonly StringName HeadlineLabel = "HeadlineLabel";
    public static readonly StringName SubtitleLabel = "SubtitleLabel";
    public static readonly StringName CaptionLabel = "CaptionLabel";
    public static readonly StringName AccentButton = "AccentButton";
    public static readonly StringName FlatButton = "FlatButton";
    public static readonly StringName ChipButton = "ChipButton";
    public static readonly StringName DangerButton = "DangerButton";
    public static readonly StringName CardPanel = "CardPanel";
    public static readonly StringName BackgroundPanel = "BackgroundPanel";
    public static readonly StringName BarPanel = "BarPanel";
    public static readonly StringName SheetPanel = "SheetPanel";
    public static readonly StringName ToastPanel = "ToastPanel";
    public static readonly StringName ScrimPanel = "ScrimPanel";

    // ---- Elementos
    public static readonly StringName FontColor = "font_color";
    public static readonly StringName FontHoverColor = "font_hover_color";
    public static readonly StringName FontPressedColor = "font_pressed_color";
    public static readonly StringName FontFocusColor = "font_focus_color";
    public static readonly StringName FontHoverPressedColor = "font_hover_pressed_color";
    public static readonly StringName FontDisabledColor = "font_disabled_color";
    public static readonly StringName FontPlaceholderColor = "font_placeholder_color";
    public static readonly StringName FontSelectedColor = "font_selected_color";
    public static readonly StringName FontReadonlyColor = "font_readonly_color";
    public static readonly StringName FontSeparatorColor = "font_separator_color";
    public static readonly StringName FontAccelColor = "font_accelerator_color";
    public static readonly StringName FontOutlineColor = "font_outline_color";
    public static readonly StringName IconNormalColor = "icon_normal_color";
    public static readonly StringName IconHoverColor = "icon_hover_color";
    public static readonly StringName IconPressedColor = "icon_pressed_color";
    public static readonly StringName IconFocusColor = "icon_focus_color";
    public static readonly StringName IconDisabledColor = "icon_disabled_color";
    public static readonly StringName CaretColor = "caret_color";
    public static readonly StringName SelectionColor = "selection_color";
    public static readonly StringName ClearButtonColor = "clear_button_color";
    public static readonly StringName ClearButtonColorPressed = "clear_button_color_pressed";
    public static readonly StringName BackgroundColor = "background_color";

    public static readonly StringName Normal = "normal";
    public static readonly StringName Hover = "hover";
    public static readonly StringName Pressed = "pressed";
    public static readonly StringName HoverPressed = "hover_pressed";
    public static readonly StringName Disabled = "disabled";
    public static readonly StringName Focus = "focus";
    public static readonly StringName ReadOnly = "read_only";
    public static readonly StringName PanelItem = "panel";
    public static readonly StringName EmbeddedBorder = "embedded_border";
    public static readonly StringName EmbeddedUnfocusedBorder = "embedded_unfocused_border";
    public static readonly StringName Slider = "slider";
    public static readonly StringName GrabberArea = "grabber_area";
    public static readonly StringName GrabberAreaHighlight = "grabber_area_highlight";
    public static readonly StringName Scroll = "scroll";
    public static readonly StringName ScrollFocus = "scroll_focus";
    public static readonly StringName Grabber = "grabber";
    public static readonly StringName GrabberHighlight = "grabber_highlight";
    public static readonly StringName GrabberPressed = "grabber_pressed";
    public static readonly StringName Background = "background";
    public static readonly StringName Fill = "fill";
    public static readonly StringName Separator = "separator";
    public static readonly StringName Hovered = "hover";
    public static readonly StringName Cursor = "cursor";
    public static readonly StringName CursorUnfocused = "cursor_unfocused";
    public static readonly StringName Selected = "selected";
    public static readonly StringName SelectedFocus = "selected_focus";
    public static readonly StringName FontSize = "font_size";
    public static readonly StringName TitleColor = "title_color";
    public static readonly StringName LineSpacing = "line_spacing";

    // ---- Constantes
    public static readonly StringName Separation = "separation";
    public static readonly StringName HSeparation = "h_separation";
    public static readonly StringName VSeparation = "v_separation";
    public static readonly StringName MarginLeft = "margin_left";
    public static readonly StringName MarginRight = "margin_right";
    public static readonly StringName MarginTop = "margin_top";
    public static readonly StringName MarginBottom = "margin_bottom";
    public static readonly StringName MinimumGrabThickness = "minimum_grab_thickness";
    public static readonly StringName CenterGrabber = "center_grabber";
    public static readonly StringName GrabberOffset = "grabber_offset";
}
