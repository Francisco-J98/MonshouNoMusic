using System;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Gestures;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Reproductor a pantalla completa.
/// <list type="bullet">
/// <item>Carátula con gestos: swipe ← siguiente, → anterior (la imagen sigue al dedo con resistencia
/// elástica), ↓ cerrar, toque = play/pausa, doble toque = favorito, pulsación larga = menú.</item>
/// <item>Se reorganiza solo: vertical (carátula arriba) o apaisado (carátula a la izquierda, controles
/// a la derecha) según la proporción del espacio disponible.</item>
/// <item>Actualización por frame Zero-GC mediante <see cref="PlayerBinding"/>.</item>
/// </list>
/// </summary>
public sealed partial class NowPlayingView : Control
{
    private readonly ArtworkView _art = new() { CornerRadius = 16f };
    private readonly SwipeArea _swipe = new() { DetectDoubleTap = true };
    private readonly Label _title = new() { ThemeTypeVariation = ThemeNames.TitleLabel };
    private readonly Label _artist = new() { ThemeTypeVariation = ThemeNames.SubtitleLabel };
    private readonly Label _album = new() { ThemeTypeVariation = ThemeNames.CaptionLabel };
    private readonly Label _elapsed = new() { ThemeTypeVariation = ThemeNames.CaptionLabel };
    private readonly Label _total = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ValueSlider _seek = new() { CustomMinimumSize = new Vector2(0, 40) };
    private readonly IconButton _play = new(IconKind.Play, "Reproducir", 72f) { Filled = true, IconScale = 0.42f };
    private readonly IconButton _prev = new(IconKind.Previous, "Anterior", 56f) { IconScale = 0.55f };
    private readonly IconButton _next = new(IconKind.Next, "Siguiente", 56f) { IconScale = 0.55f };
    private readonly IconButton _shuffle = new(IconKind.Shuffle, "Aleatorio");
    private readonly IconButton _repeat = new(IconKind.Repeat, "Repetir");
    private readonly IconButton _heart = new(IconKind.Heart, "Favorito");
    private readonly Control _artHolder = new();
    private readonly VBoxContainer _controls = new();
    private readonly BoxContainer _layout = new();
    private Button? _sleepButton;
    private Button? _speedButton;
    private readonly Label _sleepTime = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, MouseFilter = MouseFilterEnum.Ignore };
    private string _sleepText = string.Empty;
    private string _sleepTimeText = string.Empty;
    private int _speedIndex = -1;
    private PlayerBinding? _binding;
    private bool _landscape;
    private float _slideVelocity;

    /// <summary>El usuario pidió cerrar (chevron o swipe hacia abajo).</summary>
    public event Action? CloseRequested;

    /// <summary>Mostrar el botón de cerrar (en multipanel no aplica).</summary>
    public bool Closable { get; set; } = true;

    public ArtworkView Artwork => _art;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            NodeLifetime.FreeDetached(_art, _swipe, _title, _artist, _album, _elapsed, _total, _seek, _artHolder, _controls, _layout, _play, _prev, _next, _shuffle, _repeat, _heart);
        }
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        var background = new PanelContainer { ThemeTypeVariation = ThemeNames.BackgroundPanel, MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);
        AddChild(new AmbientGlow { Name = "Glow" });
        AddChild(new StarfieldBackground());

        foreach (Label l in (ReadOnlySpan<Label>)[_title, _artist, _album])
        {
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            l.ClipText = true;
            l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }

        _title.AddThemeFontSizeOverride(ThemeNames.FontSize, 24);

        // Cabecera
        IconButton close = UiFactory.Icon(IconKind.ChevronDown, "Cerrar", () => CloseRequested?.Invoke());
        close.Visible = Closable;
        Label header = UiFactory.Label("Reproduciendo ahora", ThemeNames.CaptionLabel);
        header.HorizontalAlignment = HorizontalAlignment.Center;
        header.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        HBoxContainer top = UiFactory.HBox(4, close, header, UiFactory.Icon(IconKind.More, "Opciones", ShowMenu));

        // Carátula con gestos
        _artHolder.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _artHolder.SizeFlagsVertical = SizeFlags.ExpandFill;
        _artHolder.CustomMinimumSize = new Vector2(160, 160);
        _artHolder.AddChild(_art);
        _artHolder.AddChild(_swipe);
        _artHolder.Resized += LayoutArtwork;
        _swipe.Gesture += OnArtworkGesture;
        _swipe.Dragged += offset => _art.SlideOffset = GestureMath.Rubber(offset.X, _art.Size.X * 0.45f);
        _swipe.DragCancelled += () => _slideVelocity = 0;

        // Títulos
        VBoxContainer titles = UiFactory.VBox(2, _title, _artist, _album);
        titles.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        HBoxContainer titleRow = UiFactory.HBox(8, titles, _heart);

        // Progreso
        _seek.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _elapsed.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _total.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        VBoxContainer seek = UiFactory.VBox(0, _seek, UiFactory.Margin(UiFactory.HBox(0, _elapsed, _total), 10, 0, 10, 0));

        // Transporte
        // Separación de 4: con 8 la fila pedía 328 dp y no cabía en el panel derecho de escritorio (304 útiles).
        HBoxContainer transport = UiFactory.HBox(4, _shuffle, UiFactory.Spacer(), _prev, _play, _next, UiFactory.Spacer(), _repeat);
        transport.Alignment = BoxContainer.AlignmentMode.Center;

        // Accesos
        HBoxContainer extras = UiFactory.HBox(4,
            UiFactory.Icon(IconKind.Lyrics, "Letra", () => OpenSection(Section.Lyrics)),
            UiFactory.Spacer(),
            UiFactory.Icon(IconKind.Queue, "Cola", () => OpenSection(Section.Queue)),
            UiFactory.Spacer(),
            UiFactory.Icon(IconKind.Visualizer, "Visualizador", () => OpenSection(Section.Visualizer)),
            UiFactory.Spacer(),
            UiFactory.Icon(IconKind.Equalizer, "Ecualizador", () => OpenSection(Section.Equalizer)),
            UiFactory.Spacer(),
            UiFactory.Icon(IconKind.Car, "Modo coche", EnterCarMode));

        _controls.AddThemeConstantOverride(ThemeNames.Separation, 10);
        _controls.AddChild(titleRow);
        _controls.AddChild(seek);
        _controls.AddChild(transport);
        _controls.AddChild(extras);

        // Temporizador de apagado y velocidad: el texto del botón muestra el estado (tiempo que queda, 1,25×).
        _sleepButton = PlaybackExtras.PillButton(PlaybackExtras.SleepIdleText, "Temporizador de apagado", static () =>
        {
            if (UiContext.Current is { } ui)
            {
                PlaybackExtras.ShowSleepTimer(ui);
            }
        });
        _speedButton = PlaybackExtras.PillButton("Velocidad 1×", "Velocidad de reproducción", static () =>
        {
            if (UiContext.Current is { } ui)
            {
                PlaybackExtras.ShowSpeed(ui);
            }
        });
        // La cuenta atrás va en una etiqueta propia, a la derecha dentro del botón: así el texto del botón es
        // fijo y cada segundo solo cambia una cadena que ya está en la caché de duraciones.
        _sleepTime.HorizontalAlignment = HorizontalAlignment.Right;
        _sleepTime.VerticalAlignment = VerticalAlignment.Center;
        _sleepButton.AddChild(_sleepTime);
        _sleepTime.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _sleepTime.OffsetRight = -14;
        _controls.AddChild(UiFactory.HBox(8, _sleepButton, _speedButton));
        _controls.SizeFlagsHorizontal = SizeFlags.ExpandFill;

        _layout.AddThemeConstantOverride(ThemeNames.Separation, 20);
        _layout.SizeFlagsVertical = SizeFlags.ExpandFill;
        _layout.AddChild(_artHolder);
        _layout.AddChild(_controls);

        VBoxContainer root = UiFactory.VBox(12, top, _layout);
        MarginContainer margin = UiFactory.Margin(root, 20, 8, 20, 20);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        _binding = new PlayerBinding
        {
            Title = _title,
            Artist = _artist,
            Album = _album,
            Artwork = _art,
            Seek = _seek,
            Elapsed = _elapsed,
            Total = _total,
            PlayPause = _play,
            Shuffle = _shuffle,
            Repeat = _repeat,
            Favorite = _heart,
        };
        _binding.Wire(_prev, _next);
        Resized += UpdateOrientation;
        UpdateOrientation();
    }

    private void UpdateOrientation()
    {
        bool landscape = Size.X > Size.Y * 1.15f;
        if (landscape == _landscape && _layout.Vertical != landscape)
        {
            return;
        }

        _landscape = landscape;
        _layout.Vertical = !landscape;
        _controls.SizeFlagsVertical = landscape ? SizeFlags.ShrinkCenter : SizeFlags.ShrinkEnd;
        _controls.CustomMinimumSize = landscape ? new Vector2(Math.Min(460, Size.X * 0.5f), 0) : Vector2.Zero;
    }

    private void LayoutArtwork()
    {
        Vector2 holder = _artHolder.Size;
        float side = MathF.Max(0, MathF.Min(holder.X, holder.Y));
        var pos = new Vector2((holder.X - side) * 0.5f, (holder.Y - side) * 0.5f);
        _art.Position = pos;
        _art.Size = new Vector2(side, side);
        _swipe.Position = pos;
        _swipe.Size = new Vector2(side, side);
    }

    public override void _Process(double delta)
    {
        UiContext? ui = UiContext.Current;
        if (ui is null || !IsVisibleInTree())
        {
            return;
        }

        _binding?.Update(ui);
        UpdateExtras(ui);

        // Vuelta elástica de la carátula a su sitio (muelle crítico, sin asignaciones).
        if (!_swipe.IsDragging && Math.Abs(_art.SlideOffset) > 0.5f)
        {
            float k = 1f - MathF.Exp(-14f * (float)delta);
            _art.SlideOffset += (0f - _art.SlideOffset) * k + (_slideVelocity * (float)delta);
            _slideVelocity *= 0.85f;
        }
        else if (!_swipe.IsDragging && _art.SlideOffset != 0)
        {
            _art.SlideOffset = 0;
        }
    }

    /// <summary>Texto de los botones de temporizador y velocidad. Solo toca los nodos cuando cambia (Zero-GC).</summary>
    private void UpdateExtras(UiContext ui)
    {
        string sleep = PlaybackExtras.SleepButtonText(ui);
        if (!ReferenceEquals(sleep, _sleepText) && _sleepButton is not null)
        {
            _sleepText = sleep;
            _sleepButton.Text = sleep;
            _sleepButton.Alignment = ReferenceEquals(sleep, PlaybackExtras.SleepTimedText) ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        }

        string time = PlaybackExtras.SleepTimeText(ui);
        if (!ReferenceEquals(time, _sleepTimeText))
        {
            _sleepTimeText = time;
            _sleepTime.Text = time;
        }

        int speed = PlaybackExtras.SpeedIndex(ui.Playback?.PlaybackSpeed ?? 1f);
        if (speed != _speedIndex && _speedButton is not null)
        {
            _speedIndex = speed;
            _speedButton.Text = string.Concat("Velocidad ", PlaybackExtras.SpeedLabel(PlaybackExtras.Speeds[speed]));
        }
    }

    private void OnArtworkGesture(GestureKind kind)
    {
        UiContext? ui = UiContext.Current;
        switch (kind)
        {
            case GestureKind.SwipeLeft:
                ui?.Playback?.Next();
                _art.SlideOffset = _art.Size.X * 0.35f; // entra la siguiente desde la derecha
                break;
            case GestureKind.SwipeRight:
                ui?.Playback?.Previous();
                _art.SlideOffset = -_art.Size.X * 0.35f;
                break;
            case GestureKind.SwipeDown when Closable:
                CloseRequested?.Invoke();
                break;
            case GestureKind.Tap:
                ui?.Playback?.TogglePlayPause();
                break;
            case GestureKind.DoubleTap:
                if (ui is not null && ui.NowPlaying.Track is { } t)
                {
                    _ = TrackActions.ToggleFavoriteAsync(ui, t);
                }

                break;
            case GestureKind.LongPress:
                ShowMenu();
                break;
        }
    }

    private void ShowMenu()
    {
        if (UiContext.Current?.NowPlaying.Track is { } track)
        {
            TrackActions.ShowMenu(track);
        }
    }

    private void OpenSection(Section section)
    {
        UiContext.Current?.Navigation?.ShowSection(section);
        if (Closable)
        {
            CloseRequested?.Invoke();
        }
    }

    private static void EnterCarMode()
    {
        UiContext.Current?.SettingsCoordinator?.Update(s => s with { Orientation = OrientationPreference.CarMode });
    }
}
