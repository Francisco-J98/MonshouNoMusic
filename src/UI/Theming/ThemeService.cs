using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Services;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Theming;

/// <summary>
/// Gestor de temas (implementa <see cref="IThemeService"/>).
/// <list type="bullet">
/// <item>Construye UN <see cref="Theme"/> de Godot con <see cref="StyleBoxFlat"/> compartidos y lo asigna a
/// la ventana raíz: todos los controles (y ventanas emergentes) lo heredan.</item>
/// <item>Cambiar de modo o de acento NO recrea el tema: se mutan colores de los StyleBox existentes y los
/// colores del tema con señales bloqueadas, y se emite un único <c>changed</c> (una sola propagación).</item>
/// <item>Acento automático desde la carátula: al cambiar de pista se pide una miniatura de 64 px a la caché
/// LRU, se cuantiza con <see cref="DominantColorExtractor"/> (Zero-GC, <c>stackalloc</c>) y el acento se
/// anima (~350 ms) interpolando la paleta en <see cref="Update"/>.</item>
/// <item>Presets de modo como <see cref="Resource"/> (<c>res://themes/*.tres</c>) con respaldo compilado.</item>
/// </list>
/// Solo hilo principal.
/// </summary>
public sealed class ThemeService : IThemeService,
    IEventListener<ArtworkLoadedEvent>,
    IDisposable
{
    public const int ArtworkSampleSizePx = 64;
    private const float TransitionSeconds = 0.35f;

    private static readonly string[] PresetPaths =
    [
        "res://themes/amoled.tres",
        "res://themes/slate.tres",
        "res://themes/light.tres",
    ];

    private readonly AppEventHub _events;
    private readonly IArtworkCache<ImageTexture>? _artwork;
    // Indexados por ThemeMode efectivo (System nunca es efectivo: su hueco repite AMOLED).
    private readonly ThemePalette[] _bases = new ThemePalette[5];
    private readonly int[] _cornerRadius = [12, 12, 12, 12, 14];
    private readonly int[] _fontSize = [16, 16, 16, 16, 16];

    // StyleBox compartidos (se mutan; nunca se recrean).
    private readonly StyleBoxFlat _background = new();
    private readonly StyleBoxFlat _surface = new();
    private readonly StyleBoxFlat _card = new();
    private readonly StyleBoxFlat _bar = new();
    private readonly StyleBoxFlat _sheet = new();
    private readonly StyleBoxFlat _toast = new();
    private readonly StyleBoxFlat _scrim = new();
    private readonly StyleBoxFlat _popup = new();
    private readonly StyleBoxFlat _buttonNormal = new();
    private readonly StyleBoxFlat _buttonHover = new();
    private readonly StyleBoxFlat _buttonPressed = new();
    private readonly StyleBoxFlat _buttonDisabled = new();
    private readonly StyleBoxFlat _focus = new();
    private readonly StyleBoxFlat _accentNormal = new();
    private readonly StyleBoxFlat _accentHover = new();
    private readonly StyleBoxFlat _accentPressed = new();
    private readonly StyleBoxFlat _dangerNormal = new();
    private readonly StyleBoxFlat _dangerPressed = new();
    private readonly StyleBoxFlat _chipNormal = new();
    private readonly StyleBoxFlat _chipPressed = new();
    private readonly StyleBoxFlat _flatHover = new();
    private readonly StyleBoxFlat _flatPressed = new();
    private readonly StyleBoxFlat _input = new();
    private readonly StyleBoxFlat _inputFocus = new();
    private readonly StyleBoxFlat _scrollTrack = new();
    private readonly StyleBoxFlat _scrollGrabber = new();
    private readonly StyleBoxFlat _scrollGrabberHi = new();
    private readonly StyleBoxFlat _progressBg = new();
    private readonly StyleBoxFlat _progressFill = new();
    private readonly StyleBoxFlat _menuHover = new();
    private readonly StyleBoxFlat _separator = new();
    private readonly StyleBoxEmpty _empty = new();

    private ThemePalette _from;
    private ThemePalette _target;
    private ThemePalette _current;
    private float _transition = 1f;
    private uint _userAccent;
    private uint _artworkAccent;
    private ArtworkKey _pendingArtwork;
    private ArtworkKey _trackArtwork;
    private TrackId _trackId;
    private bool _disposed;

    public ThemeService(AppEventHub events, IArtworkCache<ImageTexture>? artworkCache, ThemeMode mode, uint userAccent, bool accentFromArtwork)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _artwork = artworkCache;
        LoadPresets();

        Mode = mode;
        _userAccent = userAccent;
        AccentFromArtwork = accentFromArtwork;
        _current = _target = _from = ThemePalettes.WithAccent(_bases[(int)EffectiveMode], userAccent);

        Theme = new Theme();
        BuildTheme();
        ApplyPalette(_current);
        _events.ArtworkLoaded.Subscribe(this);
    }

    /// <summary>Tema de Godot compartido (asignado a <c>GetTree().Root.Theme</c> por el shell).</summary>
    public Theme Theme { get; }

    public ThemeMode Mode { get; private set; }

    /// <summary>Modo resuelto (System → oscuro AMOLED o claro según el SO).</summary>
    public ThemeMode EffectiveMode => ThemePalettes.Effective(Mode, IsSystemDark());

    public ThemePalette Palette => _current;

    /// <summary>Paleta destino (sin interpolación en curso).</summary>
    public ThemePalette TargetPalette => _target;

    public bool AccentFromArtwork { get; private set; }

    public uint UserAccent => _userAccent;

    public bool IsAnimating => _transition < 1f;

    /// <summary>Radio de esquina del modo activo (dp).</summary>
    public int CornerRadius => _cornerRadius[(int)EffectiveMode];

    /// <summary>Aumenta en cada cambio de paleta aplicado: los controles con dibujo propio lo comparan en <c>_Process</c>.</summary>
    public int Revision { get; private set; }

    // ------------------------------------------------------------------ IThemeService

    public void SetMode(ThemeMode mode)
    {
        Mode = mode;
        int effective = (int)EffectiveMode;
        _cornerRadius[effective] = Math.Clamp(_cornerRadius[effective], 0, 32);
        ApplyCornerRadius();
        Retarget(animate: false);
    }

    public void SetAccent(uint rgba, bool fromArtwork)
    {
        bool enabledNow = fromArtwork && !AccentFromArtwork;
        _userAccent = rgba;
        AccentFromArtwork = fromArtwork;
        if (enabledNow)
        {
            // Recién activado: se toma ya el color de la pista que suena, sin esperar al cambio de canción (1.1.1).
            OnTrackArtwork(_trackArtwork, _trackId);
            return;
        }

        if (!fromArtwork)
        {
            _pendingArtwork = ArtworkKey.None;
            _artworkAccent = 0;
        }

        Retarget(animate: true);
    }

    public uint ExtractDominantColor(ReadOnlySpan<byte> rgba8Pixels, int width, int height) =>
        DominantColorExtractor.Extract(rgba8Pixels, width, height, 4, _userAccent);

    // ------------------------------------------------------------------ Acento por carátula

    /// <summary>Pista actual cambiada: pide su miniatura o vuelve al acento del usuario.</summary>
    public void OnTrackArtwork(ArtworkKey key, TrackId track)
    {
        _trackArtwork = key;
        _trackId = track;
        _pendingArtwork = ArtworkKey.None;
        if (!AccentFromArtwork || _artwork is null || !key.IsValid)
        {
            _artworkAccent = 0;
            Retarget(animate: true);
            return;
        }

        if (_artwork.TryGet(key, ArtworkSampleSizePx, out ImageTexture? texture) && texture is not null)
        {
            UseArtwork(texture);
            return;
        }

        _pendingArtwork = key;
        _artwork.Request(key, track, ArtworkSampleSizePx);
    }

    public void OnEvent(in ArtworkLoadedEvent e)
    {
        if (!_pendingArtwork.IsValid || e.Key != _pendingArtwork || e.SizePx != ArtworkSampleSizePx)
        {
            return;
        }

        _pendingArtwork = ArtworkKey.None;
        if (e.Success && _artwork is not null && _artwork.TryGet(e.Key, ArtworkSampleSizePx, out ImageTexture? texture) && texture is not null)
        {
            UseArtwork(texture);
        }
        else
        {
            _artworkAccent = 0;
            Retarget(animate: true);
        }
    }

    private void UseArtwork(ImageTexture texture)
    {
        // Una vez por cambio de pista (no es hot-path): copia de 64×64×4 = 16 KiB.
        using Image? image = texture.GetImage();
        if (image is null || image.IsEmpty())
        {
            return;
        }

        if (image.IsCompressed())
        {
            image.Decompress();
        }

        if (image.GetFormat() != Image.Format.Rgba8)
        {
            image.Convert(Image.Format.Rgba8);
        }

        byte[] data = image.GetData();
        _artworkAccent = DominantColorExtractor.Extract(data, image.GetWidth(), image.GetHeight(), 4, _userAccent);
        Retarget(animate: true);
    }

    // ------------------------------------------------------------------ Animación

    /// <summary>Avanza la transición de paleta. Zero-GC (structs + StringName cacheados).</summary>
    public void Update(double delta)
    {
        if (_transition >= 1f)
        {
            return;
        }

        _transition = Math.Min(1f, _transition + ((float)delta / TransitionSeconds));
        float eased = 1f - ((1f - _transition) * (1f - _transition) * (1f - _transition)); // ease-out cubic
        ApplyPalette(ThemePalettes.Lerp(_from, _target, eased));
        if (_transition >= 1f)
        {
            _events.ThemeChanged.Publish(new ThemeChangedEvent(Mode, _target.Accent, AccentFromArtwork && _artworkAccent != 0));
        }
    }

    /// <summary>Re-evalúa el modo del sistema (llamar al volver de segundo plano).</summary>
    public void RefreshSystemMode()
    {
        if (Mode == ThemeMode.System)
        {
            ApplyCornerRadius();
            Retarget(animate: false);
        }
    }

    private void Retarget(bool animate)
    {
        uint accent = AccentFromArtwork && _artworkAccent != 0 ? _artworkAccent : _userAccent;
        ThemePalette target = ThemePalettes.WithAccent(_bases[(int)EffectiveMode], accent);
        if (target == _target && _transition >= 1f)
        {
            return;
        }

        _target = target;
        if (animate)
        {
            _from = _current;
            _transition = 0f;
            return;
        }

        _from = target;
        _transition = 1f;
        ApplyPalette(target);
        _events.ThemeChanged.Publish(new ThemeChangedEvent(Mode, target.Accent, AccentFromArtwork && _artworkAccent != 0));
    }

    // ------------------------------------------------------------------ Construcción del tema

    private void LoadPresets()
    {
        _bases[0] = ThemePalettes.AmoledBase;
        _bases[1] = ThemePalettes.SlateBase;
        _bases[2] = ThemePalettes.LightBase;
        _bases[3] = ThemePalettes.AmoledBase;
        _bases[4] = ThemePalettes.StellarBase;
        for (int i = 0; i < PresetPaths.Length; i++)
        {
            string path = PresetPaths[i];
            if (!ResourceLoader.Exists(path))
            {
                continue;
            }

            if (ResourceLoader.Load(path) is AppThemeResource preset)
            {
                _bases[i] = preset.ToPalette();
                _cornerRadius[i] = Math.Clamp(preset.CornerRadius, 0, 32);
                _fontSize[i] = Math.Clamp(preset.BaseFontSize, 10, 28);
            }
            else
            {
                Logger.Log(LogLevel.Warning, LogCategory.Theme, $"Preset de tema no válido: {path}; se usa la paleta compilada.");
            }
        }
    }

    private void BuildTheme()
    {
        Theme t = Theme;
        int fontSize = _fontSize[(int)EffectiveMode];
        t.DefaultFontSize = fontSize;

        // Variaciones de tipo
        t.SetTypeVariation(ThemeNames.TitleLabel, ThemeNames.Label);
        t.SetTypeVariation(ThemeNames.HeadlineLabel, ThemeNames.Label);
        t.SetTypeVariation(ThemeNames.SubtitleLabel, ThemeNames.Label);
        t.SetTypeVariation(ThemeNames.CaptionLabel, ThemeNames.Label);
        t.SetTypeVariation(ThemeNames.AccentButton, ThemeNames.Button);
        t.SetTypeVariation(ThemeNames.FlatButton, ThemeNames.Button);
        t.SetTypeVariation(ThemeNames.ChipButton, ThemeNames.Button);
        t.SetTypeVariation(ThemeNames.DangerButton, ThemeNames.Button);
        t.SetTypeVariation(ThemeNames.CardPanel, ThemeNames.PanelContainer);
        t.SetTypeVariation(ThemeNames.BackgroundPanel, ThemeNames.PanelContainer);
        t.SetTypeVariation(ThemeNames.BarPanel, ThemeNames.PanelContainer);
        t.SetTypeVariation(ThemeNames.SheetPanel, ThemeNames.PanelContainer);
        t.SetTypeVariation(ThemeNames.ToastPanel, ThemeNames.PanelContainer);
        t.SetTypeVariation(ThemeNames.ScrimPanel, ThemeNames.PanelContainer);

        t.SetFontSize(ThemeNames.FontSize, ThemeNames.TitleLabel, fontSize + 6);
        t.SetFontSize(ThemeNames.FontSize, ThemeNames.HeadlineLabel, fontSize + 14);
        t.SetFontSize(ThemeNames.FontSize, ThemeNames.SubtitleLabel, fontSize - 2);
        t.SetFontSize(ThemeNames.FontSize, ThemeNames.CaptionLabel, fontSize - 4);
        t.SetFontSize(ThemeNames.FontSize, ThemeNames.ChipButton, fontSize - 2);

        // Paneles
        Margins(_background, 0);
        Margins(_surface, 0);
        Margins(_card, 12);
        Margins(_bar, 8);
        Margins(_sheet, 16);
        Margins(_toast, 14);
        Margins(_scrim, 0);
        Margins(_popup, 8);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.Panel, _surface);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.PanelContainer, _empty);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.BackgroundPanel, _background);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.CardPanel, _card);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.BarPanel, _bar);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.SheetPanel, _sheet);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.ToastPanel, _toast);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.ScrimPanel, _scrim);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.PopupPanel, _popup);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.PopupMenu, _popup);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.TooltipPanel, _popup);
        t.SetStylebox(ThemeNames.PanelItem, ThemeNames.AcceptDialog, _sheet);
        t.SetStylebox(ThemeNames.EmbeddedBorder, ThemeNames.Window, _sheet);
        t.SetStylebox(ThemeNames.EmbeddedUnfocusedBorder, ThemeNames.Window, _sheet);

        // Botones (objetivo táctil ≥ 48 dp: margen vertical 14 + fuente 16 + 14 ≈ 48)
        foreach (StyleBoxFlat box in (ReadOnlySpan<StyleBoxFlat>)[_buttonNormal, _buttonHover, _buttonPressed, _buttonDisabled, _accentNormal, _accentHover, _accentPressed, _dangerNormal, _dangerPressed, _flatHover, _flatPressed])
        {
            box.ContentMarginLeft = 18;
            box.ContentMarginRight = 18;
            box.ContentMarginTop = 12;
            box.ContentMarginBottom = 12;
        }

        foreach (StyleBoxFlat box in (ReadOnlySpan<StyleBoxFlat>)[_chipNormal, _chipPressed])
        {
            box.ContentMarginLeft = 14;
            box.ContentMarginRight = 14;
            box.ContentMarginTop = 8;
            box.ContentMarginBottom = 8;
        }

        _focus.DrawCenter = false;
        _focus.SetBorderWidthAll(2);
        _focus.SetExpandMarginAll(2);

        SetButtonBoxes(ThemeNames.Button, _buttonNormal, _buttonHover, _buttonPressed, _buttonDisabled);
        SetButtonBoxes(ThemeNames.OptionButton, _buttonNormal, _buttonHover, _buttonPressed, _buttonDisabled);
        SetButtonBoxes(ThemeNames.MenuButton, _empty, _flatHover, _flatPressed, _empty);
        SetButtonBoxes(ThemeNames.AccentButton, _accentNormal, _accentHover, _accentPressed, _buttonDisabled);
        SetButtonBoxes(ThemeNames.DangerButton, _dangerNormal, _dangerPressed, _dangerPressed, _buttonDisabled);
        SetButtonBoxes(ThemeNames.FlatButton, _empty, _flatHover, _flatPressed, _empty);
        SetButtonBoxes(ThemeNames.ChipButton, _chipNormal, _chipNormal, _chipPressed, _chipNormal);
        SetButtonBoxes(ThemeNames.CheckBox, _empty, _flatHover, _flatPressed, _empty);
        SetButtonBoxes(ThemeNames.CheckButton, _empty, _flatHover, _flatPressed, _empty);
        SetButtonBoxes(ThemeNames.ColorPickerButton, _buttonNormal, _buttonHover, _buttonPressed, _buttonDisabled);

        // Entradas de texto
        Margins(_input, 12);
        Margins(_inputFocus, 12);
        _inputFocus.SetBorderWidthAll(2);
        t.SetStylebox(ThemeNames.Normal, ThemeNames.LineEdit, _input);
        t.SetStylebox(ThemeNames.Focus, ThemeNames.LineEdit, _inputFocus);
        t.SetStylebox(ThemeNames.ReadOnly, ThemeNames.LineEdit, _input);
        t.SetStylebox(ThemeNames.Normal, ThemeNames.TextEdit, _input);
        t.SetStylebox(ThemeNames.Focus, ThemeNames.TextEdit, _inputFocus);
        t.SetStylebox(ThemeNames.ReadOnly, ThemeNames.TextEdit, _input);

        // Scroll y progreso
        _scrollTrack.ContentMarginLeft = 4;
        _scrollTrack.ContentMarginRight = 4;
        t.SetStylebox(ThemeNames.Scroll, ThemeNames.VScrollBar, _scrollTrack);
        t.SetStylebox(ThemeNames.ScrollFocus, ThemeNames.VScrollBar, _scrollTrack);
        t.SetStylebox(ThemeNames.Grabber, ThemeNames.VScrollBar, _scrollGrabber);
        t.SetStylebox(ThemeNames.GrabberHighlight, ThemeNames.VScrollBar, _scrollGrabberHi);
        t.SetStylebox(ThemeNames.GrabberPressed, ThemeNames.VScrollBar, _scrollGrabberHi);
        t.SetStylebox(ThemeNames.Scroll, ThemeNames.HScrollBar, _scrollTrack);
        t.SetStylebox(ThemeNames.ScrollFocus, ThemeNames.HScrollBar, _scrollTrack);
        t.SetStylebox(ThemeNames.Grabber, ThemeNames.HScrollBar, _scrollGrabber);
        t.SetStylebox(ThemeNames.GrabberHighlight, ThemeNames.HScrollBar, _scrollGrabberHi);
        t.SetStylebox(ThemeNames.GrabberPressed, ThemeNames.HScrollBar, _scrollGrabberHi);
        t.SetStylebox(ThemeNames.Background, ThemeNames.ProgressBar, _progressBg);
        t.SetStylebox(ThemeNames.Fill, ThemeNames.ProgressBar, _progressFill);

        // Menús emergentes y separadores
        t.SetStylebox(ThemeNames.Hover, ThemeNames.PopupMenu, _menuHover);
        _separator.ContentMarginTop = 1;
        _separator.ContentMarginBottom = 1;
        t.SetStylebox(ThemeNames.Separator, ThemeNames.HSeparator, _separator);
        t.SetStylebox(ThemeNames.Separator, ThemeNames.VSeparator, _separator);
        t.SetStylebox(ThemeNames.Separator, ThemeNames.PopupMenu, _separator);
        t.SetConstant(ThemeNames.VSeparation, ThemeNames.PopupMenu, 14);
        t.SetConstant(ThemeNames.Separation, ThemeNames.HSeparator, 9);

        // Espaciado de contenedores (rejilla de 8 dp)
        t.SetConstant(ThemeNames.Separation, ThemeNames.BoxContainer, 8);
        t.SetConstant(ThemeNames.Separation, ThemeNames.VBoxContainer, 8);
        t.SetConstant(ThemeNames.Separation, ThemeNames.HBoxContainer, 8);
        t.SetConstant(ThemeNames.HSeparation, ThemeNames.GridContainer, 8);
        t.SetConstant(ThemeNames.VSeparation, ThemeNames.GridContainer, 8);

        ApplyCornerRadius();
    }

    private void SetButtonBoxes(StringName type, StyleBox normal, StyleBox hover, StyleBox pressed, StyleBox disabled)
    {
        Theme.SetStylebox(ThemeNames.Normal, type, normal);
        Theme.SetStylebox(ThemeNames.Hover, type, hover);
        Theme.SetStylebox(ThemeNames.Pressed, type, pressed);
        Theme.SetStylebox(ThemeNames.HoverPressed, type, pressed);
        Theme.SetStylebox(ThemeNames.Disabled, type, disabled);
        Theme.SetStylebox(ThemeNames.Focus, type, _focus);
    }

    private void ApplyCornerRadius()
    {
        int r = _cornerRadius[(int)EffectiveMode];
        foreach (StyleBoxFlat box in (ReadOnlySpan<StyleBoxFlat>)[_card, _buttonNormal, _buttonHover, _buttonPressed, _buttonDisabled, _accentNormal, _accentHover, _accentPressed, _dangerNormal, _dangerPressed, _flatHover, _flatPressed, _input, _inputFocus, _focus, _popup, _menuHover, _toast])
        {
            box.SetCornerRadiusAll(r);
            box.AntiAliasing = true;
        }

        _chipNormal.SetCornerRadiusAll(999);
        _chipPressed.SetCornerRadiusAll(999);
        _scrollGrabber.SetCornerRadiusAll(4);
        _scrollGrabberHi.SetCornerRadiusAll(4);
        _progressBg.SetCornerRadiusAll(4);
        _progressFill.SetCornerRadiusAll(4);
        _sheet.CornerRadiusTopLeft = r + 8;
        _sheet.CornerRadiusTopRight = r + 8;
        _sheet.CornerRadiusBottomLeft = r + 8;
        _sheet.CornerRadiusBottomRight = r + 8;
    }

    private static void Margins(StyleBox box, float value) => box.SetContentMarginAll(value);

    /// <summary>Aplica una paleta: muta StyleBoxes y colores con señales bloqueadas y emite un único cambio.</summary>
    private void ApplyPalette(in ThemePalette p)
    {
        _current = p;
        Color bg = new(p.Background);
        Color surface = new(p.Surface);
        Color variant = new(p.SurfaceVariant);
        Color on = new(p.OnBackground);
        Color muted = new(p.OnSurfaceMuted);
        Color accent = new(p.Accent);
        Color onAccent = new(p.OnAccent);
        Color divider = new(p.Divider);
        Color danger = new(0xE5484DFF);
        Color hover = on with { A = 0.08f };
        Color pressed = on with { A = 0.16f };

        _background.BgColor = bg;
        _surface.BgColor = surface;
        _card.BgColor = surface;
        _bar.BgColor = surface;
        _sheet.BgColor = surface;
        _toast.BgColor = variant;
        _scrim.BgColor = new Color(0, 0, 0, 0.55f);
        _popup.BgColor = variant;
        _popup.BorderColor = divider;
        _popup.SetBorderWidthAll(1);
        _buttonNormal.BgColor = variant;
        _buttonHover.BgColor = variant.Lerp(on, 0.06f);
        _buttonPressed.BgColor = variant.Lerp(on, 0.14f);
        _buttonDisabled.BgColor = variant with { A = 0.5f };
        _focus.BorderColor = accent;
        _accentNormal.BgColor = accent;
        _accentHover.BgColor = accent.Lerp(onAccent, 0.08f);
        _accentPressed.BgColor = accent.Lerp(onAccent, 0.18f);
        _dangerNormal.BgColor = danger;
        _dangerPressed.BgColor = danger.Darkened(0.15f);
        _chipNormal.BgColor = variant;
        _chipPressed.BgColor = accent;
        _flatHover.BgColor = hover;
        _flatPressed.BgColor = pressed;
        _input.BgColor = variant;
        _inputFocus.BgColor = variant;
        _inputFocus.BorderColor = accent;
        _scrollTrack.BgColor = Colors.Transparent;
        _scrollGrabber.BgColor = muted with { A = 0.35f };
        _scrollGrabberHi.BgColor = accent;
        _progressBg.BgColor = variant;
        _progressFill.BgColor = accent;
        _menuHover.BgColor = accent with { A = 0.22f };
        _separator.BgColor = divider;

        Theme t = Theme;
        t.SetBlockSignals(true);
        t.SetColor(ThemeNames.FontColor, ThemeNames.Label, on);
        t.SetColor(ThemeNames.FontColor, ThemeNames.TitleLabel, on);
        t.SetColor(ThemeNames.FontColor, ThemeNames.HeadlineLabel, on);
        t.SetColor(ThemeNames.FontColor, ThemeNames.SubtitleLabel, muted);
        t.SetColor(ThemeNames.FontColor, ThemeNames.CaptionLabel, muted);
        t.SetColor(ThemeNames.FontColor, ThemeNames.TooltipLabel, on);

        ButtonColors(ThemeNames.Button, on, on, muted);
        ButtonColors(ThemeNames.OptionButton, on, on, muted);
        ButtonColors(ThemeNames.MenuButton, on, on, muted);
        ButtonColors(ThemeNames.FlatButton, on, accent, muted);
        ButtonColors(ThemeNames.CheckBox, on, on, muted);
        ButtonColors(ThemeNames.CheckButton, on, on, muted);
        ButtonColors(ThemeNames.LinkButton, accent, accent, muted);
        ButtonColors(ThemeNames.AccentButton, onAccent, onAccent, muted);
        ButtonColors(ThemeNames.DangerButton, Colors.White, Colors.White, muted);
        t.SetColor(ThemeNames.FontColor, ThemeNames.ChipButton, on);
        t.SetColor(ThemeNames.FontHoverColor, ThemeNames.ChipButton, on);
        t.SetColor(ThemeNames.FontPressedColor, ThemeNames.ChipButton, onAccent);
        t.SetColor(ThemeNames.FontHoverPressedColor, ThemeNames.ChipButton, onAccent);
        t.SetColor(ThemeNames.FontFocusColor, ThemeNames.ChipButton, on);

        foreach (StringName type in (ReadOnlySpan<StringName>)[ThemeNames.LineEdit, ThemeNames.TextEdit])
        {
            t.SetColor(ThemeNames.FontColor, type, on);
            t.SetColor(ThemeNames.FontPlaceholderColor, type, muted);
            t.SetColor(ThemeNames.FontReadonlyColor, type, muted);
            t.SetColor(ThemeNames.FontSelectedColor, type, onAccent);
            t.SetColor(ThemeNames.CaretColor, type, accent);
            t.SetColor(ThemeNames.SelectionColor, type, accent with { A = 0.45f });
        }

        t.SetColor(ThemeNames.ClearButtonColor, ThemeNames.LineEdit, muted);
        t.SetColor(ThemeNames.ClearButtonColorPressed, ThemeNames.LineEdit, accent);
        t.SetColor(ThemeNames.BackgroundColor, ThemeNames.TextEdit, Colors.Transparent);

        t.SetColor(ThemeNames.FontColor, ThemeNames.PopupMenu, on);
        t.SetColor(ThemeNames.FontHoverColor, ThemeNames.PopupMenu, on);
        t.SetColor(ThemeNames.FontDisabledColor, ThemeNames.PopupMenu, muted);
        t.SetColor(ThemeNames.FontSeparatorColor, ThemeNames.PopupMenu, muted);
        t.SetColor(ThemeNames.FontAccelColor, ThemeNames.PopupMenu, muted);
        t.SetColor(ThemeNames.TitleColor, ThemeNames.Window, on);
        t.SetColor(ThemeNames.FontColor, ThemeNames.ProgressBar, on);
        t.SetColor(ThemeNames.FontColor, ThemeNames.ItemList, on);
        t.SetColor(ThemeNames.FontSelectedColor, ThemeNames.ItemList, onAccent);
        t.SetColor(ThemeNames.FontColor, ThemeNames.Tree, on);
        t.SetBlockSignals(false);
        t.EmitChanged();
        Revision++;
    }

    private void ButtonColors(StringName type, Color normal, Color active, Color disabled)
    {
        Theme t = Theme;
        t.SetColor(ThemeNames.FontColor, type, normal);
        t.SetColor(ThemeNames.FontHoverColor, type, normal);
        t.SetColor(ThemeNames.FontFocusColor, type, normal);
        t.SetColor(ThemeNames.FontPressedColor, type, active);
        t.SetColor(ThemeNames.FontHoverPressedColor, type, active);
        t.SetColor(ThemeNames.FontDisabledColor, type, disabled);
        t.SetColor(ThemeNames.IconNormalColor, type, normal);
        t.SetColor(ThemeNames.IconHoverColor, type, normal);
        t.SetColor(ThemeNames.IconFocusColor, type, normal);
        t.SetColor(ThemeNames.IconPressedColor, type, active);
        t.SetColor(ThemeNames.IconDisabledColor, type, disabled);
    }

    private static bool IsSystemDark() =>
        !DisplayServer.IsDarkModeSupported() || DisplayServer.IsDarkMode();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _events.ArtworkLoaded.Unsubscribe(this);
    }
}
