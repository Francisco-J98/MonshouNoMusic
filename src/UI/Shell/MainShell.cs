using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.App;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Layout;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Views;
using AppLayout = MonshouNoMusic.Core.Domain.LayoutMode;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Shell;

/// <summary>
/// Raíz de la interfaz (<c>res://scenes/Main.tscn</c>). Compone los servicios de UI y reorganiza los
/// mismos nodos persistentes según el <see cref="AppLayout"/>:
/// <list type="bullet">
/// <item><b>Portrait</b>: barra superior · página · mini reproductor · navegación inferior; reproductor
/// completo como capa deslizante.</item>
/// <item><b>Landscape</b> (teléfono girado): riel lateral · página · mini reproductor.</item>
/// <item><b>DesktopMultiPanel</b>: barra lateral · página · panel derecho (Ahora / Cola / Letra) ·
/// barra de transporte inferior.</item>
/// <item><b>Car</b>: vista de conducción a pantalla completa.</item>
/// </list>
/// Cambiar de layout reparenta nodos existentes (no recrea páginas ni pierde scroll/estado).
/// Gestiona también Atrás (Android/Escape), atajos de teclado, sesión de reproducción y el ciclo de vida.
/// </summary>
public sealed partial class MainShell : Control,
    IEventListener<TrackChangedEvent>,
    IEventListener<LibraryChangedEvent>,
    IEventListener<LayoutChangedEvent>
{
    private const float FullPlayerAnimSeconds = 0.28f;

    private static readonly StringName ActionToggle = "ui_accept";

    private readonly UiScale _uiScale = new() { Name = "UiScale" };
    private readonly PanelContainer _background = new() { ThemeTypeVariation = ThemeNames.BackgroundPanel, Name = "Background" };
    private readonly SafeAreaContainer _safeArea = new() { Name = "SafeArea" };
    private readonly Control _frame = new() { Name = "Frame" };
    private readonly Control _pageHost = new() { Name = "PageHost", ClipContents = true };
    private readonly TopBar _topBar = new() { Name = "TopBar" };
    private readonly NavBar _navBar = new() { Name = "NavBar" };
    private readonly MiniPlayer _mini = new() { Name = "MiniPlayer" };
    private readonly TransportBar _transport = new() { Name = "TransportBar" };
    private readonly NowPlayingView _fullPlayer = new() { Name = "FullPlayer" };
    private readonly DialogHost _dialogs = new() { Name = "Dialogs" };
    private readonly ToastHost _toasts = new() { Name = "Toasts" };
    private Control? _sidePanel;
    private NowPlayingView? _sideNowPlaying;
    private QueueView? _sideQueue;
    private LyricsView? _sideLyrics;
    private Control? _sideContent;
    private CarModeView? _car;
    private Control? _layoutRoot;

    private AppEventHub? _events;
    private ThemeService? _theme;
    private SettingsCoordinator? _settings;
    private OrientationController? _orientation;
    private NavigationController? _navigation;
    private UiContext? _ui;
    private AppLayout _layout = (AppLayout)255;
    private float _fullPlayerT;
    private bool _fullPlayerOpen;
    private double _backArmed;
    private double _sessionSaveCountdown = -1;
    private TrackId _pendingSeekTrack;
    private double _pendingSeekSeconds;
    private int _trackLoadGeneration;
    private string _dataDirectory = string.Empty;
    private readonly System.Threading.Lock _sessionGate = new();
    private volatile bool _sessionReady;

    /// <summary>Layout activo.</summary>
    public AppLayout CurrentLayout => _layout;

    public NavigationController? Navigation => _navigation;

    public UiContext? Context => _ui;

    public NowPlayingView FullPlayer => _fullPlayer;

    public bool IsFullPlayerOpen => _fullPlayerOpen;

    /// <summary>Se completa cuando la biblioteca está lista y la UI cargó sus datos iniciales.</summary>
    public Task Initialized { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Construye el contexto de UI. Se hace en <c>_Ready</c> y NO en <c>_EnterTree</c>: cuando Main es la
    /// escena principal, el árbol entra entero de una vez y el <c>_EnterTree</c> del shell se ejecuta antes
    /// que el <c>_Ready</c> del autoload <see cref="AppBootstrap"/>, que es donde se registran ajustes,
    /// biblioteca, motor y demás servicios. Resolverlos allí dejaba el contexto vacío (botones sin efecto).
    /// El <c>_Ready</c> del autoload (hermano anterior en la raíz) sí precede siempre al del shell.
    /// </summary>
    private void ComposeContext()
    {
        AppBootstrap? app = AppBootstrap.Instance;
        ServiceRegistry services = app?.Services ?? new ServiceRegistry();
        _events = app?.Events ?? new AppEventHub();
        _dataDirectory = app?.Platform.DataDirectory ?? OS.GetUserDataDir();

        services.TryGet(out ISettingsStore? store);
        AppSettings settings = store?.Current ?? new AppSettings();
        services.TryGet(out IArtworkCache<ImageTexture>? artwork);
        _theme = new ThemeService(_events, artwork, settings.Theme, settings.AccentRgba, settings.AccentFromArtwork);
        if (!services.IsRegistered<ThemeService>())
        {
            services.Register(_theme);
            services.Register<Core.Contracts.UI.IThemeService>(_theme);
        }

        _ui = new UiContext(services, _events, _theme);
        UiContext.Current = _ui;
        if (store is not null)
        {
            _settings = new SettingsCoordinator(store, _theme, _ui.Engine, _ui.Equalizer);
            _ui.SettingsCoordinator = _settings;
            services.TryGet(out Core.Contracts.Audio.IPlaybackSpeedControl? speedControl);
            UiContext context = _ui;
            _settings.AudioApplied = audio =>
            {
                // Velocidad: a los reproductores de Godot (hilo principal) y al controlador, que la comunica a
                // la notificación para que su barra avance al ritmo real.
                speedControl?.ApplySpeed(audio.PlaybackSpeed, audio.PreservePitch);
                context.Playback?.ApplyAudioSettings(audio);
            };
        }

        // En el shell y en la raíz: la herencia de temas se corta si el shell cuelga de un Node que no es
        // Control (p. ej. una escena de pruebas), y la raíz cubre además los popups (ventanas).
        Theme = _theme.Theme;
        GetTree().Root.Theme = _theme.Theme;
        GetTree().QuitOnGoBack = false;
        if (!(app?.Platform.IsMobile ?? false))
        {
            // Tamaño mínimo en dp físicos: el modo vertical más estrecho que soporta el layout.
            GetTree().Root.MinSize = new Vector2I(360, 480);
        }
    }

    public override void _Ready()
    {
        ComposeContext();
        UiContext ui = _ui!;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _uiScale.Platform = ui.Platform;
        AddChild(_uiScale);

        _background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _background.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_background);
        AddChild(new StarfieldBackground { Name = "Starfield" });
        AddChild(new TouchHoverReset { Name = "TouchHoverReset" });
        _safeArea.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_safeArea);
        _safeArea.AddChild(_frame);

        // Capas superiores (dentro del área segura): reproductor completo, toasts y diálogos.
        var overlay = new Control { Name = "Overlay", MouseFilter = MouseFilterEnum.Ignore };
        _safeArea.AddChild(overlay);
        _fullPlayer.Visible = false;
        _fullPlayer.CloseRequested += CloseFullPlayer;
        overlay.AddChild(_fullPlayer);
        overlay.AddChild(_toasts);
        overlay.AddChild(_dialogs);
        ui.Dialogs = _dialogs;
        ui.Toasts = _toasts;

        _navigation = new NavigationController(_pageHost, CreateSection);
        _navigation.Changed += OnNavigationChanged;
        ui.Navigation = _navigation;
        _navBar.SectionSelected += section =>
        {
            CloseFullPlayer();
            _navigation.ShowSection(section);
        };
        _topBar.BackPressed += () => HandleBack();
        _mini.ExpandRequested += OpenFullPlayer;
        _transport.ExpandRequested += OpenFullPlayer;

        _orientation = new OrientationController(_events!, ui.IsMobile, () => GetViewportRect().Size, _settings?.Current.Orientation ?? OrientationPreference.Auto);
        ui.Orientation = _orientation;
        if (_settings is not null)
        {
            _settings.Orientation = _orientation;
        }

        _events!.TrackChanged.Subscribe(this);
        _events.LibraryChanged.Subscribe(this);
        _events.LayoutChanged.Subscribe(this);
        GetTree().Root.GoBackRequested += OnGoBackRequested;
        GetTree().Root.SizeChanged += OnRootResized;
        GetTree().Root.FilesDropped += OnFilesDropped;

        _navigation.ShowSection(Section.Library);
        ApplyLayout(_orientation.CurrentLayout);
        Initialized = InitializeAsync();
    }

    /// <summary>Espera a la biblioteca (ajustes + SQLite) y carga datos y sesión.</summary>
    private async Task InitializeAsync()
    {
        Core.Contracts.Platform.IAppStatus? status = _ui?.Status;
        bool ready = status is not null && await status.LibraryReady.ConfigureAwait(true);
        if (!IsInstanceValid(this))
        {
            return;
        }

        _settings?.ReloadFromStore();
        if (!ready)
        {
            _ui?.Toast("No se pudo abrir la biblioteca: " + (status?.LibraryError ?? "error desconocido") + ". Usa «Copiar diagnóstico» en Ajustes.");
            return;
        }

        if (_ui?.Playback is { } playbackController)
        {
            // Con la app en segundo plano en Android el bucle principal está parado y la sesión no se guardaba
            // al cambiar de pista: si el sistema cerraba la app, al volver aparecía la canción de horas antes.
            playbackController.TrackStartedInBackground = SaveSession;
        }

        if (_navigation?.GetRoot(Section.Library) is LibraryView library)
        {
            library.Reload();
        }

        if (_settings?.Current.ResumeLastSessionOnStart == true)
        {
            try
            {
                RestoreSession();
            }
            catch (Exception ex)
            {
                Logger.Exception(LogCategory.UI, ex, "Restauración de la sesión");
            }
        }

        _sessionReady = true;

        Logger.Info(LogCategory.UI, "Interfaz lista.");
    }

    public override void _ExitTree()
    {
        if (_ui?.Playback is { } playbackController)
        {
            playbackController.TrackStartedInBackground = null;
        }

        SaveSession();
        if (_events is not null)
        {
            _events.TrackChanged.Unsubscribe(this);
            _events.LibraryChanged.Unsubscribe(this);
            _events.LayoutChanged.Unsubscribe(this);
        }

        if (IsInstanceValid(GetTree()?.Root))
        {
            GetTree().Root.GoBackRequested -= OnGoBackRequested;
            GetTree().Root.SizeChanged -= OnRootResized;
            GetTree().Root.FilesDropped -= OnFilesDropped;
        }

        _settings?.FlushAsync().Wait(TimeSpan.FromSeconds(2));
        _orientation?.Dispose();
        _theme?.Dispose();
        _navigation?.FreeAll();
        NodeLifetime.FreeDetached(_topBar, _navBar, _mini, _transport, _pageHost, _sidePanel, _car, _sideNowPlaying, _sideQueue, _sideLyrics, _sideContent);
        RoundedPainter.Release();

        if (UiContext.Current == _ui)
        {
            UiContext.Current = null;
        }
    }

    // ------------------------------------------------------------------ Frame

    public override void _Process(double delta)
    {
        _theme?.Update(delta);
        _settings?.Tick(delta);
        _orientation?.Update(delta);

        if (_backArmed > 0)
        {
            _backArmed -= delta;
        }

        AnimateFullPlayer((float)delta);

        if (_sessionSaveCountdown > 0)
        {
            _sessionSaveCountdown -= delta;
            if (_sessionSaveCountdown <= 0)
            {
                _sessionSaveCountdown = -1;
                SaveSession();
            }
        }
    }

    private void OnRootResized() => _orientation?.Evaluate();

    /// <summary>
    /// Escritorio: soltar carpetas (o archivos, se usa su carpeta) sobre la ventana las añade a la
    /// biblioteca y las escanea.
    /// </summary>
    private void OnFilesDropped(string[] files)
    {
        if (_ui is null || files.Length == 0)
        {
            return;
        }

        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string? folder = Directory.Exists(file) ? file : Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(folder))
            {
                folders.Add(folder);
            }
        }

        UiContext ui = _ui;
        _ = AddDroppedAsync(ui, folders);
    }

    private static async Task AddDroppedAsync(UiContext ui, HashSet<string> folders)
    {
        foreach (string folder in folders)
        {
            await SettingsView.AddLibraryFolderAsync(ui, folder).ConfigureAwait(true);
        }
    }

    public void OnEvent(in LayoutChangedEvent e) => ApplyLayout(e.Current);

    // ------------------------------------------------------------------ Layouts

    /// <summary>Reorganiza la UI para el layout indicado (público para pruebas).</summary>
    public void ApplyLayout(AppLayout layout)
    {
        if (layout == _layout && _layoutRoot is not null)
        {
            return;
        }

        AppLayout previous = _layout;
        _layout = layout;
        DetachPersistent();
        if (_layoutRoot is not null)
        {
            // El modo coche reutiliza su vista persistente como raíz (ya desacoplada arriba):
            // solo se liberan los contenedores efímeros del layout.
            if (_layoutRoot.GetParent() == _frame)
            {
                _frame.RemoveChild(_layoutRoot);
            }

            if (_layoutRoot != _car)
            {
                _layoutRoot.QueueFree();
            }

            _layoutRoot = null;
        }

        Control root = layout switch
        {
            AppLayout.DesktopMultiPanel => BuildMultiPanel(),
            AppLayout.Landscape => BuildLandscape(),
            AppLayout.Car => BuildCar(),
            _ => BuildPortrait(),
        };
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _frame.AddChild(root);
        _layoutRoot = root;
        _frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _toasts.BottomOffset = layout switch
        {
            AppLayout.Portrait => 150f,
            AppLayout.DesktopMultiPanel => 104f,
            _ => 88f,
        };

        if (layout == AppLayout.Car)
        {
            CloseFullPlayer(immediate: true);
        }

        OnNavigationChanged();
        Logger.Info(LogCategory.UI, $"Layout: {previous} → {layout}");
    }

    private void DetachPersistent()
    {
        foreach (Control c in (ReadOnlySpan<Control>)[_topBar, _navBar, _mini, _transport, _pageHost])
        {
            c.GetParent()?.RemoveChild(c);
        }

        if (_sidePanel?.GetParent() is Node p)
        {
            p.RemoveChild(_sidePanel);
        }

        if (_car?.GetParent() is Node c2)
        {
            c2.RemoveChild(_car);
        }
    }

    private VBoxContainer BuildPortrait()
    {
        _navBar.Style = NavBarStyle.Bottom;
        _pageHost.SizeFlagsVertical = SizeFlags.ExpandFill;
        _pageHost.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        VBoxContainer root = UiFactory.VBox(0, _topBar, _pageHost, _mini, _navBar);
        _mini.Visible = true;
        return root;
    }

    private HBoxContainer BuildLandscape()
    {
        _navBar.Style = NavBarStyle.Rail;
        _pageHost.SizeFlagsVertical = SizeFlags.ExpandFill;
        _pageHost.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        VBoxContainer content = UiFactory.VBox(0, _topBar, _pageHost, _mini);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _mini.Visible = true;
        return UiFactory.HBox(0, _navBar, content);
    }

    private VBoxContainer BuildMultiPanel()
    {
        _navBar.Style = NavBarStyle.Sidebar;
        _pageHost.SizeFlagsVertical = SizeFlags.ExpandFill;
        _pageHost.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        VBoxContainer center = UiFactory.VBox(0, _topBar, _pageHost);
        center.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Control side = EnsureSidePanel();
        HBoxContainer main = UiFactory.HBox(0, _navBar, center, side);
        main.SizeFlagsVertical = SizeFlags.ExpandFill;
        return UiFactory.VBox(0, main, _transport);
    }

    private CarModeView BuildCar()
    {
        _car ??= new CarModeView { Name = "CarMode" };
        return _car;
    }

    /// <summary>Panel derecho del multipanel: pestañas Ahora / Cola / Letra con instancias propias.</summary>
    private Control EnsureSidePanel()
    {
        if (_sidePanel is not null)
        {
            return _sidePanel;
        }

        _sideNowPlaying = new NowPlayingView { Closable = false, Name = "SideNowPlaying" };
        _sideQueue = new QueueView { Name = "SideQueue" };
        _sideLyrics = new LyricsView { Name = "SideLyrics" };
        var content = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        _sideContent = content;
        foreach (Control view in (ReadOnlySpan<Control>)[_sideNowPlaying, _sideQueue, _sideLyrics])
        {
            view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            view.Visible = false;
            content.AddChild(view);
        }

        _sideNowPlaying.Visible = true;
        var tabs = new HBoxContainer();
        Button[] buttons = new Button[3];
        string[] names = ["Ahora", "Cola", "Letra"];
        Control[] views = [_sideNowPlaying, _sideQueue, _sideLyrics];
        for (int i = 0; i < 3; i++)
        {
            int index = i;
            buttons[i] = UiFactory.Chip(names[i], i == 0, _ =>
            {
                for (int j = 0; j < 3; j++)
                {
                    views[j].Visible = j == index;
                    buttons[j].SetPressedNoSignal(j == index);
                    if (views[j] is PageView page)
                    {
                        if (j == index)
                        {
                            page.NotifyShown();
                        }
                        else
                        {
                            page.NotifyHidden();
                        }
                    }
                }
            });
            tabs.AddChild(buttons[i]);
        }

        VBoxContainer panel = UiFactory.VBox(8, UiFactory.Margin(tabs, 12, 8, 12, 0), content);
        PanelContainer wrapper = UiFactory.Panel(panel, ThemeNames.BarPanel);
        wrapper.CustomMinimumSize = new Vector2(360, 0);
        wrapper.Name = "SidePanel";
        _sidePanel = wrapper;
        return wrapper;
    }

    // ------------------------------------------------------------------ Navegación

    private PageView CreateSection(Section section) => section switch
    {
        Section.Library => Instantiate<LibraryView>(ViewScenes.Library),
        Section.Playlists => Instantiate<PlaylistsView>(ViewScenes.Playlists),
        Section.Queue => Instantiate<QueueView>(ViewScenes.Queue),
        Section.Lyrics => Instantiate<LyricsView>(ViewScenes.Lyrics),
        Section.Visualizer => Instantiate<VisualizerView>(ViewScenes.Visualizer),
        Section.Equalizer => Instantiate<EqualizerView>(ViewScenes.Equalizer),
        _ => Instantiate<SettingsView>(ViewScenes.Settings),
    };

    /// <summary>Instancia la escena .tscn de la vista (o el script directamente si falta la escena).</summary>
    private static T Instantiate<T>(string path) where T : PageView, new()
    {
        if (ResourceLoader.Exists(path) && ResourceLoader.Load(path) is PackedScene scene && scene.Instantiate() is T view)
        {
            return view;
        }

        Logger.Log(LogLevel.Warning, LogCategory.UI, $"Escena no disponible ({path}); se crea {typeof(T).Name} por código.");
        return new T();
    }

    private void OnNavigationChanged()
    {
        if (_navigation is null)
        {
            return;
        }

        PageView? page = _navigation.Current;
        _topBar.Set(page?.Title ?? string.Empty, _navigation.Depth > 1, null);
        // Teléfono apaisado: el alto es escaso (≈ 360 dp) y el riel ya indica la sección, así que el título
        // solo se muestra cuando hay que poder volver atrás.
        bool compactLandscape = _layout == AppLayout.Landscape && _navigation.Depth <= 1;
        _topBar.Visible = page?.HidesTopBar != true && !compactLandscape;
        _navBar.SetCurrent(_navigation.CurrentSection);
    }

    // ------------------------------------------------------------------ Reproductor completo

    public void OpenFullPlayer()
    {
        if (_layout == AppLayout.Car)
        {
            return;
        }

        _fullPlayerOpen = true;
        _fullPlayer.Visible = true;
        _fullPlayer.MoveToFront();
        _dialogs.MoveToFront();
    }

    public void CloseFullPlayer() => CloseFullPlayer(immediate: false);

    private void CloseFullPlayer(bool immediate)
    {
        _fullPlayerOpen = false;
        if (immediate)
        {
            _fullPlayerT = 0;
            _fullPlayer.Visible = false;
        }
    }

    private void AnimateFullPlayer(float delta)
    {
        float target = _fullPlayerOpen ? 1f : 0f;
        if (Math.Abs(_fullPlayerT - target) < 0.0001f)
        {
            return;
        }

        _fullPlayerT = Mathf.MoveToward(_fullPlayerT, target, delta / FullPlayerAnimSeconds);
        float eased = 1f - ((1f - _fullPlayerT) * (1f - _fullPlayerT));
        float height = _fullPlayer.GetParent<Control>()?.Size.Y ?? Size.Y;
        _fullPlayer.Position = new Vector2(0, (1f - eased) * height);
        if (_fullPlayerT <= 0f)
        {
            _fullPlayer.Visible = false;
        }
    }

    // ------------------------------------------------------------------ Atrás y teclado

    private void OnGoBackRequested() => HandleBack();

    /// <summary>Atrás: diálogo → reproductor completo → página → sección; en la raíz, doble pulsación para salir.</summary>
    public bool HandleBack()
    {
        if (_dialogs.IsOpen)
        {
            _dialogs.Cancel();
            return true;
        }

        if (_fullPlayerOpen)
        {
            CloseFullPlayer();
            return true;
        }

        if (_layout == AppLayout.Car)
        {
            _settings?.Update(s => s with { Orientation = OrientationPreference.Auto });
            return true;
        }

        if (_navigation?.Back() == true)
        {
            return true;
        }

        if (_ui?.IsMobile != true)
        {
            return false;
        }

        if (_ui.Engine?.State is PlaybackState.Playing or PlaybackState.Loading && _ui.Platform?.MoveToBackground() == true)
        {
            // Con música sonando, Atrás deja la app en segundo plano (como el botón de inicio) en vez de
            // cerrarla y cortar la reproducción.
            SaveSession();
            return true;
        }

        if (_backArmed > 0)
        {
            SaveSession();
            GetTree().Quit();
            return true;
        }

        _backArmed = 2.0;
        _ui.Toast("Pulsa Atrás otra vez para salir");
        return true;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(UiActions.Cancel))
        {
            if (HandleBack())
            {
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        if (@event is not InputEventKey { Pressed: true, Echo: false } key || _ui?.Playback is not { } playback)
        {
            return;
        }

        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit)
        {
            return;
        }

        bool handled = true;
        switch (key.Keycode)
        {
            case Key.Space:
                playback.TogglePlayPause();
                break;
            case Key.Right when key.CtrlPressed:
                playback.Next();
                break;
            case Key.Left when key.CtrlPressed:
                playback.Previous();
                break;
            case Key.Right when key.ShiftPressed:
                playback.Seek(Math.Max(0, (_ui.Engine?.Snapshot.PositionSeconds ?? 0) + 10));
                break;
            case Key.Left when key.ShiftPressed:
                playback.Seek(Math.Max(0, (_ui.Engine?.Snapshot.PositionSeconds ?? 0) - 10));
                break;
            case Key.L when key.CtrlPressed:
                _navigation?.ShowSection(Section.Library);
                break;
            case Key.F11:
                DisplayServer.WindowSetMode(DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Fullscreen ? DisplayServer.WindowMode.Windowed : DisplayServer.WindowMode.Fullscreen);
                break;
            default:
                handled = false;
                break;
        }

        if (handled)
        {
            GetViewport().SetInputAsHandled();
        }

        _ = ActionToggle;
    }

    public override void _Notification(int what)
    {
        switch ((long)what)
        {
            case NotificationApplicationPaused:
            case NotificationWMCloseRequest:
                SaveSession();
                _settings?.FlushAsync();
                break;
            case NotificationApplicationResumed:
            case NotificationApplicationFocusIn:
                _theme?.RefreshSystemMode();
                _safeArea.Recompute();
                break;
        }
    }

    // ------------------------------------------------------------------ Pista actual

    public void OnEvent(in TrackChangedEvent e)
    {
        UiContext? ui = _ui;
        if (ui is null)
        {
            return;
        }

        TrackId id = e.Current;
        Track? current = ui.Playback?.CurrentTrack;
        if (current is not null && current.Id == id)
        {
            SetNowPlaying(current);
        }
        else if (id.IsValid)
        {
            _ = LoadNowPlayingAsync(id);
        }
        else
        {
            SetNowPlaying(null);
        }

        if (_pendingSeekTrack.IsValid && id == _pendingSeekTrack)
        {
            ui.Playback?.Seek(_pendingSeekSeconds);
            _pendingSeekTrack = TrackId.None;
        }

        _sessionSaveCountdown = 2.0;
    }

    public void OnEvent(in LibraryChangedEvent e)
    {
        UiContext? ui = _ui;
        if (ui is not null && e.TrackId.IsValid && e.TrackId == ui.NowPlaying.TrackId)
        {
            _ = LoadNowPlayingAsync(e.TrackId);
        }
    }

    private async Task LoadNowPlayingAsync(TrackId id)
    {
        UiContext? ui = _ui;
        if (ui?.Library is null)
        {
            return;
        }

        int generation = ++_trackLoadGeneration;
        Track? track = await Task.Run(async () => await ui.Library.GetTrackAsync(id, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (generation == _trackLoadGeneration && IsInstanceValid(this))
        {
            SetNowPlaying(track);
        }
    }

    private void SetNowPlaying(Track? track)
    {
        _trackLoadGeneration++;
        UiContext? ui = _ui;
        if (ui is null)
        {
            return;
        }

        ui.NowPlaying.Set(track);
        _theme?.OnTrackArtwork(track?.Artwork ?? ArtworkKey.None, track?.Id ?? TrackId.None);
    }

    // ------------------------------------------------------------------ Sesión

    private void SaveSession()
    {
        UiContext? ui = _ui;
        if (ui?.Playback is not { } playback || string.IsNullOrEmpty(_dataDirectory) || !_sessionReady)
        {
            // Hasta que la sesión anterior no se ha restaurado no se guarda nada: salir (o pasar a segundo
            // plano) durante el arranque la sobrescribía con una cola vacía.
            return;
        }

        playback.RememberPosition(); // pistas largas: por dónde iba, además de la sesión

        // Puede llamarse a la vez desde el hilo principal y desde el pool (cambio de pista en segundo plano).
        lock (_sessionGate)
        {
            int count = playback.Queue.Count;
            var ids = new TrackId[count];
            int copied = playback.Queue.CopyTo(ids, 0);
            var session = new PlaybackSession(
                copied == count ? ids : ids[..copied],
                playback.Queue.CurrentIndex,
                ui.Engine?.Snapshot.PositionSeconds ?? 0,
                playback.Queue.Repeat,
                playback.Queue.Shuffle);
            var result = SessionStore.Save(SessionStore.PathIn(_dataDirectory), session);
            if (result.IsFailure)
            {
                Logger.Log(LogLevel.Warning, LogCategory.UI, $"No se pudo guardar la sesión: {result.Error}");
            }
        }
    }

    private void RestoreSession()
    {
        UiContext? ui = _ui;
        if (ui?.Playback is not { } playback || playback.Queue.Count > 0)
        {
            return;
        }

        PlaybackSession? session = SessionStore.Load(SessionStore.PathIn(_dataDirectory));
        if (session is null || session.Queue.Length == 0 || session.Index < 0)
        {
            return;
        }

        // Se restaura la cola en su orden efectivo (sin volver a barajar) y la posición se aplica al
        // pulsar Play (seek pendiente); no se reproduce automáticamente al abrir.
        playback.Queue.Shuffle = ShuffleMode.Off;
        playback.Queue.SetQueue(session.Queue, session.Index);
        playback.Queue.Repeat = session.Repeat;
        TrackActions.PublishQueue(ui);
        TrackId current = session.Queue[session.Index];
        _pendingSeekTrack = session.PositionSeconds > 1 ? current : TrackId.None;
        _pendingSeekSeconds = session.PositionSeconds;
        _ = LoadNowPlayingAsync(current);
        Logger.Info(LogCategory.UI, $"Sesión restaurada: {session.Queue.Length} pistas en cola.");
    }
}

/// <summary>Rutas de las escenas de vistas.</summary>
public static class ViewScenes
{
    public const string Library = "res://scenes/Views/LibraryView.tscn";
    public const string Playlists = "res://scenes/Views/PlaylistsView.tscn";
    public const string Queue = "res://scenes/Views/QueueView.tscn";
    public const string Lyrics = "res://scenes/Views/LyricsView.tscn";
    public const string Visualizer = "res://scenes/Views/VisualizerView.tscn";
    public const string Equalizer = "res://scenes/Views/EqualizerView.tscn";
    public const string Settings = "res://scenes/Views/SettingsView.tscn";
}
