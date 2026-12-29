using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Environment = System.Environment;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using MonshouNoMusic.Audio.Decoding;
using MonshouNoMusic.Audio.Dsp;
using MonshouNoMusic.Audio.Engine;
using MonshouNoMusic.Audio.Output;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.Metadata.Editing;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Platform.Abstractions;
using MonshouNoMusic.Platform.Android;
using MonshouNoMusic.Platform.Desktop;
using MonshouNoMusic.Platform.GodotEngine;
using MonshouNoMusic.Platform.GodotEngine.Artwork;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Files;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.Storage.Scanning;
using MonshouNoMusic.Storage.Settings;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.App;

/// <summary>
/// Composition root de la aplicación, registrado como <b>autoload</b> en <c>project.godot</c>
/// (<c>AppBootstrap="*res://src/App/AppBootstrap.cs"</c>). Se crea antes que la escena principal.
/// <list type="number">
/// <item>Detecta plataforma y rutas.</item>
/// <item>Arranca el <see cref="Logger"/> (fichero rotativo + salida de Godot).</item>
/// <item>Registra servicios en <see cref="ServiceRegistry"/> (Fases 2–4 añaden los suyos aquí).</item>
/// <item>Fase 2 (<c>_Ready</c>): grafo de audio, motor, cola, controlador, sesión multimedia de la
/// plataforma, SQLite, escáner, ajustes y operaciones de fichero; después, en segundo plano, abre la
/// base de datos y lanza el escaneo incremental.</item>
/// <item>Fase 3: escritura atómica de tags, editor de metadatos, letras .lrc, caché LRU de
/// carátulas (<see cref="ArtworkTextureCache"/>) y playlists (SQLite + .m3u8). Al arrancar se
/// recuperan escrituras MediaStore interrumpidas.</item>
/// <item>Cada frame: drena el dispatcher de hilo principal y los canales de eventos diferidos (Zero-GC).</item>
/// </list>
/// </summary>
public partial class AppBootstrap : Node, IEventListener<PermissionChangedEvent>
{
    private GodotMainThreadDispatcher? _dispatcher;
    private AndroidPluginBridge? _android;
    private AudioEngine? _audioEngine;
    private AndroidMediaSessionBridge? _androidSession;
    private AndroidAutoBridge? _androidAuto;
    private LibraryScanner? _scanner;
    private SqliteLibraryRepository? _repository;
    private IStorageVolumeProvider? _volumes;
    private ArtworkTextureCache? _artworkCache;
    private TagFileRewriter? _tagWriter;
    private Task _startup = Task.CompletedTask;
    private readonly TaskCompletionSource<bool> _libraryReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FileLogSink? _fileSink;
    private bool _shutdown;

    /// <summary>Instancia única (autoload).</summary>
    public static AppBootstrap? Instance { get; private set; }

    /// <summary>Registro de servicios de la aplicación.</summary>
    public ServiceRegistry Services { get; } = new();

    /// <summary>Canales de eventos globales.</summary>
    public AppEventHub Events { get; } = new();

    /// <summary>Servicios de plataforma (disponible tras <c>_EnterTree</c>).</summary>
    public IPlatformServices Platform { get; private set; } = null!;

    public override void _EnterTree()
    {
        if (Instance is not null && Instance != this)
        {
            QueueFree();
            return;
        }

        Instance = this;
        ProcessMode = ProcessModeEnum.Always;
        ProcessPriority = int.MinValue; // drena eventos antes que el resto de nodos

        var platform = new GodotPlatformServices();
        Platform = platform;

        InitializeLogging(platform);
        HookUnhandledExceptions();

        _dispatcher = new GodotMainThreadDispatcher();
        Services.Register<IPlatformServices>(platform);
        Services.Register<IMainThreadDispatcher>(_dispatcher);
        Services.Register(Events);
        Services.Register<IAppStatus>(new AppStatus(this));

        int orphans = AtomicFile.CleanupOrphans(platform.DataDirectory);
        Logger.Log(LogLevel.Info, LogCategory.General,
            $"Arranque: plataforma={platform.Kind}, api={platform.AndroidApiLevel}, escala={platform.DisplayScale:F2}, temporales huérfanos={orphans}");
        Logger.Log(LogLevel.Info, LogCategory.General,
            $"Motor: Godot {Engine.GetVersionInfo()["string"].AsString()} · .NET {Environment.Version} · renderer={RenderingServer.GetCurrentRenderingMethod()}");
    }

    /// <summary>Tarea de arranque en segundo plano (ajustes + BD + primer escaneo).</summary>
    public Task Startup => _startup;

    /// <summary>
    /// Fase 4: se completa en cuanto los ajustes están cargados y la base de datos abierta (antes del
    /// escaneo). <c>true</c> si la biblioteca está disponible. La UI espera a esta tarea, no a <see cref="Startup"/>.
    /// </summary>
    public Task<bool> LibraryReady => _libraryReady.Task;

    /// <summary>Motivo por el que la biblioteca no se pudo abrir (null si se abrió o aún no se intentó).</summary>
    public string? LibraryError { get; private set; }

    public override void _Ready()
    {
        if (Instance != this)
        {
            return;
        }

        try
        {
            ComposeServices();
        }
        catch (Exception ex)
        {
            // Cualquier excepción (también las de carga de bibliotecas nativas): sin esto la interfaz se quedaba
            // esperando a la biblioteca para siempre y sin mensaje.
            Logger.Exception(LogCategory.General, ex, "Fallo al componer los servicios");
            LibraryError ??= ex.GetType().Name + ": " + ex.Message;
            _libraryReady.TrySetResult(false);
        }
    }

    private void ComposeServices()
    {
        IPlatformServices platform = Platform;
        IMainThreadDispatcher dispatcher = _dispatcher!;

        // ---- Plataforma (Android: plugin v2; antes de abrir SQLite para registrar libe_sqlite3.so).
        _android = AndroidPluginBridge.TryCreate(Events);
        if (_android is not null)
        {
            _android.Dispatcher = dispatcher;
            AndroidSqliteBootstrap.Install(_android.GetNativeLibraryDir(), _android.GetApkPath(), _android.GetSqliteLoadError());
            Services.Register(_android);
        }
        else if (platform.Kind == PlatformKind.Android)
        {
            Logger.Warning(LogCategory.Platform, "Plugin MonshouNoMusicAndroid no encontrado: sin segundo plano ni MediaStore. Activa 'Use Gradle Build' y el plugin en el preset de exportación.");
        }

        // ---- Ajustes
        var settings = new JsonSettingsStore(platform.DataDirectory);
        Services.Register<ISettingsStore>(settings);

        // ---- Biblioteca
        var repository = new SqliteLibraryRepository(Path.Join(platform.DataDirectory, "library.db"));
        _repository = repository;
        Services.Register<ILibraryRepository>(repository);
        var metadataReader = new BasicMetadataReader();
        Services.Register<IMetadataReader>(metadataReader);

        // ---- Audio
        var decodeWorker = new DecodeWorker();
        Services.Register(decodeWorker);
        AudioOutputGraph graph = AudioOutputGraph.Create(this);
        Services.Register(graph);
        var engine = new AudioEngine(graph, decodeWorker, Events);
        Services.Register<IAudioEngine>(engine);
        _audioEngine = engine;
        var queue = new PlaybackQueue();
        Services.Register<IPlaybackQueue>(queue);
        Services.Register<IEqualizer>(new GodotEqualizer(graph));
        Services.Register<IPlaybackSpeedControl>(graph);
        Services.Register<ISpectrumProvider>(new SpectrumProvider(graph));

        // ---- Sesión multimedia, permisos, volúmenes y operaciones físicas por plataforma
        IMediaSessionBridge session;
        IStoragePermissionService permissions;
        IPlatformFileGateway gateway;
        if (_android is not null)
        {
            var androidSession = new AndroidMediaSessionBridge(_android) { SnapshotProvider = () => engine.Snapshot };
            _androidSession = androidSession;
            session = androidSession;
            permissions = new AndroidStoragePermissionService(_android, platform.DataDirectory);
            gateway = new AndroidFileGateway(_android, permissions);
            _volumes = new AndroidStorageVolumeProvider(_android);
        }
        else
        {
            var node = new DesktopMediaNode { Name = "DesktopMedia" };
            AddChild(node);
            var desktop = new DesktopMediaSessionBridge(Events, dispatcher, node, volume => engine.Volume = volume);
            desktop.Start();
            session = desktop;
            permissions = new DesktopStoragePermissionService();
            gateway = new DesktopFileGateway(dispatcher);
            _volumes = new DesktopStorageVolumeProvider();
        }

        Services.Register(session);
        Services.Register(permissions);
        Services.Register(gateway);
        Services.Register(_volumes);

        var controller = new PlaybackController(engine, queue, repository, session, Events);
        Services.Register<IPlaybackController>(controller);
        _scanner = new LibraryScanner(repository, metadataReader, Events);
        Services.Register<ILibraryScanner>(_scanner);
        Services.Register<IFileOperationService>(new FileOperationService(repository, gateway, Events));

        ComposeMetadataServices(platform, repository, metadataReader, gateway, controller);

        Events.PermissionChanged.Subscribe(this);
        _startup = Task.Run(() => StartupAsync(settings, engine, permissions));
    }

    /// <summary>Fase 3: tags, carátulas, letras y playlists.</summary>
    private void ComposeMetadataServices(
        IPlatformServices platform,
        SqliteLibraryRepository repository,
        BasicMetadataReader metadataReader,
        IPlatformFileGateway gateway,
        PlaybackController controller)
    {
        // Carátula en la notificación / pantalla de bloqueo (Android) a partir de esta fase.
        controller.ArtworkReader = metadataReader;

        _tagWriter = new TagFileRewriter(gateway, metadataReader, platform.CacheDirectory);
        Services.Register<IMetadataWriter>(_tagWriter);

        var editor = new MetadataEditService(_tagWriter, repository, gateway, Events)
        {
            // Solo FLAC se lee en streaming desde disco; MP3/OGG/WAV se cargan completos en memoria.
            IsTrackStreaming = id => controller.CurrentTrack is { } current && current.Id == id &&
                                     current.Audio.Backend == DecoderBackend.ManagedStreaming,
        };
        Services.Register<IMetadataEditor>(editor);

        bool mobile = platform.IsMobile;
        _artworkCache = new ArtworkTextureCache(
            new LibraryArtworkSource(repository, metadataReader),
            Events,
            platform.CacheDirectory,
            capacity: mobile ? 256 : 512,
            byteBudget: mobile ? 48L << 20 : 128L << 20,
            workerCount: Environment.ProcessorCount >= 4 ? 2 : 1,
            maxUploadsPerFrame: mobile ? 2 : 4);
        editor.ArtworkInvalidator = _artworkCache;
        Services.Register<IArtworkCache<ImageTexture>>(_artworkCache);
        Services.Register<IArtworkEditorFactory<ImageTexture>>(new ArtworkEditorFactory());

        Services.Register<ILyricsProvider>(new LrcLyricsProvider(platform.DataDirectory, gateway, repository, Events));

        var playlists = new SqlitePlaylistRepository(repository, Events);
        Services.Register<IPlaylistRepository>(playlists);
        Services.Register<IPlaylistInterop>(new M3u8PlaylistInterop(repository, playlists));

        // Android Auto (1.1.0): catálogo navegable desde la pantalla del coche.
        if (_android is not null)
        {
            var catalog = new MediaBrowseCatalog(repository, playlists, controller.Queue)
            {
                PlayTracks = (ids, index, shuffle) =>
                {
                    if (shuffle)
                    {
                        controller.Queue.Shuffle = ShuffleMode.On;
                    }

                    controller.PlayQueue(ids, index);
                },
                PlayQueueIndex = controller.PlayAt,
                Resume = () => controller.OnEvent(new MediaCommandEvent(MediaCommand.Play, MediaCommandSource.AndroidMediaSession, 0)),
            };
            _androidAuto = new AndroidAutoBridge(_android, catalog);
        }
    }

    private async Task StartupAsync(JsonSettingsStore settings, AudioEngine engine, IStoragePermissionService permissions)
    {
        try
        {
            if ((await settings.LoadAsync(default).ConfigureAwait(false)).IsFailure)
            {
                Logger.Warning(LogCategory.Storage, "Ajustes no válidos: se usan valores por defecto.");
            }

            engine.ApplySettings(settings.Current.Audio);
            engine.Volume = settings.Current.Audio.VolumeLinear;

            var init = await _repository!.InitializeAsync(default).ConfigureAwait(false);
            if (init.IsFailure)
            {
                LibraryError = $"{init.Error}: {init.Detail}";
                Logger.Error(LogCategory.Storage, $"No se pudo abrir la biblioteca: {init.Error} {init.Detail}");
                _libraryReady.TrySetResult(false);
                return;
            }

            _libraryReady.TrySetResult(true);

            if (_tagWriter is not null)
            {
                int recovered = await _tagWriter.RecoverInterruptedAsync(default).ConfigureAwait(false);
                if (recovered > 0)
                {
                    Logger.Warning(LogCategory.Metadata, $"Escrituras de tags interrumpidas recuperadas: {recovered}");
                }
            }

            if (permissions.GetAudioReadStatus() == PermissionStatus.Granted)
            {
                await EnsureDefaultFoldersAndScanAsync().ConfigureAwait(false);
            }
            else
            {
                // Android: el escaneo empieza cuando el usuario concede READ_MEDIA_AUDIO (OnEvent).
                PermissionStatus status = await permissions.RequestAudioReadAsync(default).ConfigureAwait(false);
                Logger.Info(LogCategory.Platform, $"Permiso de lectura de audio: {status}");
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Info(LogCategory.General, "Arranque cancelado.");
        }
        catch (Exception ex)
        {
            // Tarea en segundo plano: sin esto, un fallo (p. ej. del plugin) se perdía sin dejar rastro.
            Logger.Exception(LogCategory.General, ex, "Fallo en el arranque en segundo plano");
        }
        finally
        {
            _libraryReady.TrySetResult(false);
        }
    }

    private async Task EnsureDefaultFoldersAndScanAsync()
    {
        if (_repository is null || _scanner is null || _volumes is null)
        {
            return;
        }

        var folders = await _repository.GetFoldersAsync(default).ConfigureAwait(false);
        if (folders.Count == 0)
        {
            IReadOnlyList<StorageVolume> volumes = _volumes.GetVolumes();
            foreach (string directory in _volumes.DiscoverMusicDirectories())
            {
                StorageVolumeKind kind = StorageVolumeKind.Internal;
                foreach (StorageVolume v in volumes)
                {
                    if (directory.StartsWith(v.RootPath, StringComparison.Ordinal) && v.Kind != StorageVolumeKind.Unknown)
                    {
                        kind = v.Kind;
                        break;
                    }
                }

                var added = await _repository.AddFolderAsync(directory, kind, recursive: true, default).ConfigureAwait(false);
                Logger.Info(LogCategory.Storage, $"Carpeta por defecto {directory}: {(added.IsSuccess ? "añadida" : added.Error.ToString())}");
            }
        }

        await _scanner.ScanAsync(fullRescan: false, default).ConfigureAwait(false);
    }

    /// <summary>Permiso concedido tras el diálogo de Android: primer escaneo.</summary>
    public void OnEvent(in PermissionChangedEvent e)
    {
        if (e.AudioRead == PermissionStatus.Granted && _scanner is { IsScanning: false })
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await EnsureDefaultFoldersAndScanAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.Exception(LogCategory.Storage, ex, "Fallo en el primer escaneo tras conceder el permiso");
                }
            });
        }
    }

    public override void _Process(double delta)
    {
        _dispatcher?.Drain();
        Events.DispatchDeferred();
        _artworkCache?.Pump();
    }

    /// <summary>Estado de la salida de audio para «Copiar diagnóstico»: reconexiones y paradas detectadas.</summary>
    public string DescribeAudioOutput() => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{_android?.GetAudioOutputInfo() ?? AudioServer.GetDriverName()}\n  paradas de la mezcla: {_audioEngine?.AudioStallCount ?? 0}");

    public override void _Notification(int what)
    {
        switch ((long)what)
        {
            case NotificationWMCloseRequest:
                Logger.Info(LogCategory.General, "Cierre solicitado por el sistema de ventanas.");
                Shutdown();
                break;
            case NotificationApplicationPaused:
                Logger.Info(LogCategory.Platform, "Aplicación en segundo plano.");
                Logger.Flush();
                break;
            case NotificationApplicationResumed:
                Logger.Info(LogCategory.Platform, "Aplicación reanudada.");
                _androidSession?.Resync(); // notificación y pantalla de bloqueo al día tras desbloquear
                break;
            case NotificationApplicationFocusIn:
                _androidSession?.Resync();
                break;
            case NotificationOsMemoryWarning:
                Logger.Warning(LogCategory.Platform, "Aviso de memoria baja del sistema.");
                break;
            case NotificationCrash:
                Logger.Critical(LogCategory.General, "El motor notificó un crash.");
                Logger.Flush();
                break;
        }
    }

    public override void _ExitTree()
    {
        _androidAuto?.Dispose();
        _androidAuto = null;
        if (Instance == this)
        {
            Shutdown();
            Instance = null;
        }
    }

    private void InitializeLogging(GodotPlatformServices platform)
    {
#if DEBUG
        const LogLevel minimum = LogLevel.Debug;
#else
        const LogLevel minimum = LogLevel.Info;
#endif
        try
        {
            _fileSink = new FileLogSink(platform.LogDirectory, "monshounomusic", minimumLevel: minimum);
            Logger.Start(minimum, 2048, new GodotLogSink(minimum), _fileSink);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            // Sin acceso al directorio de logs: se continúa solo con la salida de Godot.
            Logger.Start(minimum, 2048, new GodotLogSink(minimum));
            Logger.Exception(LogCategory.General, ex, "No se pudo abrir el log de fichero");
        }
    }

    private static void HookUnhandledExceptions()
    {
        AppDomain.CurrentDomain.UnhandledException += static (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                Logger.Exception(LogCategory.General, ex, "Excepción no controlada");
            }

            Logger.Flush();
        };

        TaskScheduler.UnobservedTaskException += static (_, e) =>
        {
            Logger.Exception(LogCategory.General, e.Exception, "Tarea no observada");
            e.SetObserved();
        };
    }

    private void Shutdown()
    {
        if (_shutdown)
        {
            return;
        }

        _shutdown = true;
        Logger.Info(LogCategory.General, "Apagado ordenado.");
        Events.PermissionChanged.Unsubscribe(this);
        _scanner?.Cancel();
        try
        {
            _startup.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException ex)
        {
            Logger.Exception(LogCategory.General, ex, "Arranque terminó con error");
        }

        Services.Dispose();
        Logger.Shutdown();
        _fileSink?.Dispose();
        _fileSink = null;
    }
}
