using System;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Gestures;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Modo coche: apaisado forzado, sin listas ni texto pequeño. Botones de 96–128 dp, swipe en toda la
/// pantalla para cambiar de pista (← siguiente, → anterior), toque para play/pausa y barra de progreso
/// gruesa. Pensado para usarse de un vistazo y con guantes.
/// 1.0.5: tiempos grandes, «A continuación», reloj, aleatorio/repetir a 64 dp, pantalla siempre
/// encendida mientras está visible y diseño en columna cuando la pantalla es más alta que ancha.
/// </summary>
public sealed partial class CarModeView : Control
{
    private readonly ArtworkView _art = new() { CornerRadius = 20f };
    private readonly Label _title = new() { ThemeTypeVariation = ThemeNames.HeadlineLabel };
    private readonly Label _artist = new() { ThemeTypeVariation = ThemeNames.TitleLabel };
    private readonly IconButton _play = new(IconKind.Play, "Reproducir", 112f) { Filled = true, IconScale = 0.42f };
    private readonly IconButton _prev = new(IconKind.Previous, "Anterior", 88f) { IconScale = 0.5f };
    private readonly IconButton _next = new(IconKind.Next, "Siguiente", 88f) { IconScale = 0.5f };
    private readonly ValueSlider _seek = new() { CustomMinimumSize = new Vector2(0, 56), TrackThickness = 8f, ThumbRadius = 12f };
    private readonly IconButton _shuffle = new(IconKind.Shuffle, "Aleatorio", 64f) { IconScale = 0.5f };
    private readonly IconButton _repeat = new(IconKind.Repeat, "Repetir", 64f) { IconScale = 0.5f };
    private readonly Label _elapsed = new() { ThemeTypeVariation = ThemeNames.TitleLabel };
    private readonly Label _total = new() { ThemeTypeVariation = ThemeNames.TitleLabel, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Label _upNext = new() { ThemeTypeVariation = ThemeNames.SubtitleLabel };
    private readonly Label _clock = new() { ThemeTypeVariation = ThemeNames.TitleLabel };
    private readonly SwipeArea _swipe = new() { Vertical = false };
    private BoxContainer? _root;
    private HBoxContainer? _transport;
    private MarginContainer? _margin;
    private PlayerBinding? _binding;
    private int _nowPlayingVersion = -1;
    private int _clockMinute = -1;
    private bool _keptScreenOn;
    private bool _previousKeepOn;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            NodeLifetime.FreeDetached(_art, _title, _artist, _seek, _swipe, _play, _prev, _next, _shuffle, _repeat, _elapsed, _total, _upNext, _clock);
        }
        else if (what == NotificationVisibilityChanged)
        {
            UpdateKeepScreenOn();
        }
        else if (what == NotificationExitTree && _keptScreenOn)
        {
            DisplayServer.ScreenSetKeepOn(_previousKeepOn);
            _keptScreenOn = false;
        }
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var bg = new PanelContainer { ThemeTypeVariation = ThemeNames.BackgroundPanel, MouseFilter = MouseFilterEnum.Ignore };
        bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(bg);
        AddChild(new StarfieldBackground());

        _swipe.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _swipe.Gesture += OnGesture;
        AddChild(_swipe);

        foreach (Label l in (ReadOnlySpan<Label>)[_title, _artist, _upNext])
        {
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            l.ClipText = true;
            l.MouseFilter = MouseFilterEnum.Ignore;
        }

        _art.CustomMinimumSize = new Vector2(160, 160);
        _art.SizeFlagsVertical = SizeFlags.ExpandFill;
        _art.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _art.SizeFlagsStretchRatio = 0.8f;

        var exit = new IconButton(IconKind.Close, "Salir del modo coche", 56f);
        exit.Pressed += ExitCarMode;
        _clock.MouseFilter = MouseFilterEnum.Ignore;
        HBoxContainer header = UiFactory.HBox(12, UiFactory.Label("Modo coche", ThemeNames.SubtitleLabel, ellipsis: false), UiFactory.Spacer(), _clock, exit);
        HBoxContainer transport = UiFactory.HBox(16, _shuffle, _prev, _play, _next, _repeat);
        transport.Alignment = BoxContainer.AlignmentMode.Center;
        _transport = transport;
        _elapsed.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _total.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        HBoxContainer times = UiFactory.HBox(0, _elapsed, _total);
        times.MouseFilter = MouseFilterEnum.Ignore;
        VBoxContainer seek = UiFactory.VBox(0, _seek, UiFactory.Margin(times, 12, 0, 12, 0));
        // Presupuesto vertical pensado para un móvil apaisado (~360 dp útiles): todo cabe sin recortes.
        VBoxContainer right = UiFactory.VBox(6, header, _title, _artist, _upNext, UiFactory.Spacer(false), seek, transport);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.SizeFlagsVertical = SizeFlags.ExpandFill;
        right.MouseFilter = MouseFilterEnum.Ignore;
        // BoxContainer genérico: HBoxContainer/VBoxContainer no permiten cambiar de orientación.
        var root = new BoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        root.AddChild(_art);
        root.AddChild(right);
        _root = root;
        Resized += UpdateOrientation;
        MarginContainer margin = UiFactory.Margin(root, 32, 16, 32, 16);
        _margin = margin;
        margin.MouseFilter = MouseFilterEnum.Ignore;
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        _binding = new PlayerBinding
        {
            Title = _title, Artist = _artist, Artwork = _art, PlayPause = _play, Seek = _seek,
            Elapsed = _elapsed, Total = _total, Shuffle = _shuffle, Repeat = _repeat,
        };
        _binding.Wire(_prev, _next);
        UpdateOrientation();
        UpdateKeepScreenOn();
    }

    /// <summary>En vertical (más alto que ancho) la carátula va arriba y los controles debajo.</summary>
    private void UpdateOrientation()
    {
        if (_root is null)
        {
            return;
        }

        bool tall = Size.Y > Size.X;
        _root.Vertical = tall;
        _art.SizeFlagsStretchRatio = tall ? 0.9f : 0.8f;
        _root.AddThemeConstantOverride(ThemeNames.Separation, tall ? 16 : 32);

        // Altura útil para la columna de controles. En un móvil apaisado (p. ej. 411 dp en un S25 Ultra)
        // los tamaños completos no caben y el botón de pausa quedaba cortado: se escalan por escalones.
        float avail = tall ? Size.Y * 0.55f : Size.Y;
        // En vertical manda también el ancho: los cinco botones a tamaño completo piden 544 dp y un teléfono
        // tiene entre 360 y 430 (1.1.1). Por debajo de 400 dp se estrechan además los huecos y los márgenes.
        bool narrow = tall && Size.X < 400f;
        bool compact = avail < 470f || (tall && Size.X < 552f);
        bool tight = avail < 390f || (tall && Size.X < 440f);
        bool shortHeight = avail < 390f;
        float play = tight ? 76f : compact ? 88f : 112f;
        float side = tight ? 60f : compact ? 68f : 88f;
        float extra = tight ? 48f : compact ? 52f : 64f;
        _play.CustomMinimumSize = new Vector2(play, play);
        _prev.CustomMinimumSize = _next.CustomMinimumSize = new Vector2(side, side);
        _shuffle.CustomMinimumSize = _repeat.CustomMinimumSize = new Vector2(extra, extra);
        _seek.CustomMinimumSize = new Vector2(0, tight ? 40f : compact ? 44f : 56f);
        _upNext.Visible = !shortHeight;
        _transport?.AddThemeConstantOverride(ThemeNames.Separation, narrow ? 8 : 16);
        int vMargin = compact ? 8 : 16;
        int hMargin = narrow ? 12 : compact ? 20 : 32;
        if (_margin is not null)
        {
            _margin.AddThemeConstantOverride(ThemeNames.MarginTop, vMargin);
            _margin.AddThemeConstantOverride(ThemeNames.MarginBottom, vMargin);
            _margin.AddThemeConstantOverride(ThemeNames.MarginLeft, hMargin);
            _margin.AddThemeConstantOverride(ThemeNames.MarginRight, hMargin);
        }
    }

    /// <summary>Mientras el modo coche está a la vista la pantalla no se apaga (se restaura al salir).</summary>
    private void UpdateKeepScreenOn()
    {
        bool want = IsInsideTree() && IsVisibleInTree();
        if (want && !_keptScreenOn)
        {
            _previousKeepOn = DisplayServer.ScreenIsKeptOn();
            DisplayServer.ScreenSetKeepOn(true);
            _keptScreenOn = true;
        }
        else if (!want && _keptScreenOn)
        {
            DisplayServer.ScreenSetKeepOn(_previousKeepOn);
            _keptScreenOn = false;
        }
    }

    public override void _Process(double delta)
    {
        if (UiContext.Current is { } ui && IsVisibleInTree())
        {
            _binding?.Update(ui);
            if (ui.NowPlaying.Version != _nowPlayingVersion)
            {
                _nowPlayingVersion = ui.NowPlaying.Version;
                _ = RefreshUpNextAsync(ui);
            }

            // Reloj: el texto solo se regenera al cambiar de minuto (una cadena por minuto).
            DateTime now = DateTime.Now; // struct: sin asignaciones por frame
            int minute = (now.Hour * 60) + now.Minute;
            if (minute != _clockMinute)
            {
                _clockMinute = minute;
                _clock.Text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{minute / 60:00}:{minute % 60:00}");
            }
        }
    }

    /// <summary>«A continuación: título — artista» de la siguiente pista de la cola.</summary>
    private async Task RefreshUpNextAsync(UiContext ui)
    {
        TrackId next = ui.Playback?.Queue.PeekNext() ?? default;
        if (!next.IsValid || ui.Library is null)
        {
            _upNext.Text = string.Empty;
            return;
        }

        Track? track = await Task.Run(async () => await ui.Library.GetTrackAsync(next, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (!IsInstanceValid(this))
        {
            return;
        }

        _upNext.Text = track is null
            ? string.Empty
            : track.Metadata.Artist.Length > 0
                ? string.Concat("A continuación: ", track.DisplayTitle, " — ", track.Metadata.Artist)
                : string.Concat("A continuación: ", track.DisplayTitle);
    }

    private static void OnGesture(GestureKind kind)
    {
        UiContext? ui = UiContext.Current;
        switch (kind)
        {
            case GestureKind.SwipeLeft:
                ui?.Playback?.Next();
                break;
            case GestureKind.SwipeRight:
                ui?.Playback?.Previous();
                break;
            case GestureKind.Tap:
                ui?.Playback?.TogglePlayPause();
                break;
        }
    }

    private static void ExitCarMode() =>
        UiContext.Current?.SettingsCoordinator?.Update(s => s with { Orientation = OrientationPreference.Auto });
}
