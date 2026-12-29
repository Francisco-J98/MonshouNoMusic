using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Platform.Abstractions;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Envoltorio tipado del singleton <c>MonshouNoMusicAndroid</c> (plugin Android v2 en Kotlin).
/// <para>Llamadas: se pueden invocar desde cualquier hilo (JNI adjunta el hilo llamante); esto es
/// imprescindible en segundo plano, cuando el bucle principal de Godot está detenido y las
/// actualizaciones de la sesión multimedia llegan desde el hilo del motor de audio.</para>
/// <para>Señales: el plugin las emite en el hilo de Godot (<c>runOnRenderThread</c>), que sigue
/// procesando eventos en segundo plano. Los comandos multimedia y de foco se publican de forma
/// síncrona en <see cref="AppEventHub"/> porque <c>_Process</c> no se ejecuta con la app en segundo plano.</para>
/// </summary>
public sealed class AndroidPluginBridge : IDisposable
{
    private static readonly StringName s_getApiLevel = AndroidPluginContract.Methods.GetApiLevel;
    private static readonly StringName s_getNativeLibraryDir = AndroidPluginContract.Methods.GetNativeLibraryDir;
    private static readonly StringName s_getApkPath = AndroidPluginContract.Methods.GetApkPath;
    private static readonly StringName s_getSqliteLoadError = AndroidPluginContract.Methods.GetSqliteLoadError;
    private static readonly StringName s_getAudioOutputInfo = AndroidPluginContract.Methods.GetAudioOutputInfo;
    private static readonly StringName s_startService = AndroidPluginContract.Methods.StartPlaybackService;
    private static readonly StringName s_stopService = AndroidPluginContract.Methods.StopPlaybackService;
    private static readonly StringName s_updateMetadata = AndroidPluginContract.Methods.UpdateMetadata;
    private static readonly StringName s_updateState = AndroidPluginContract.Methods.UpdatePlaybackState;
    private static readonly StringName s_requestFocus = AndroidPluginContract.Methods.RequestAudioFocus;
    private static readonly StringName s_abandonFocus = AndroidPluginContract.Methods.AbandonAudioFocus;
    private static readonly StringName s_setKeepAlive = AndroidPluginContract.Methods.SetKeepAudioAlive;
    private static readonly StringName s_permissionStatus = AndroidPluginContract.Methods.GetAudioPermissionStatus;
    private static readonly StringName s_requestPermission = AndroidPluginContract.Methods.RequestAudioPermission;
    private static readonly StringName s_requestWriteConsent = AndroidPluginContract.Methods.RequestWriteConsent;
    private static readonly StringName s_requestDeleteConsent = AndroidPluginContract.Methods.RequestDeleteConsent;
    private static readonly StringName s_getVolumes = AndroidPluginContract.Methods.GetStorageVolumes;
    private static readonly StringName s_queryAudio = AndroidPluginContract.Methods.QueryMediaStoreAudio;
    private static readonly StringName s_findEntry = AndroidPluginContract.Methods.FindMediaStoreEntry;
    private static readonly StringName s_getMediaPath = AndroidPluginContract.Methods.GetMediaPath;
    private static readonly StringName s_deleteMedia = AndroidPluginContract.Methods.DeleteMedia;
    private static readonly StringName s_renameMedia = AndroidPluginContract.Methods.RenameMedia;
    private static readonly StringName s_moveMedia = AndroidPluginContract.Methods.MoveMedia;
    private static readonly StringName s_scanFiles = AndroidPluginContract.Methods.ScanFiles;
    private static readonly StringName s_overwriteMedia = AndroidPluginContract.Methods.OverwriteMedia;
    private static readonly StringName s_openSettings = AndroidPluginContract.Methods.OpenAppSettings;
    private static readonly StringName s_provideChildren = AndroidPluginContract.Methods.ProvideChildren;
    private static readonly StringName s_notifyCatalog = AndroidPluginContract.Methods.NotifyCatalogChanged;

    private readonly GodotObject _plugin;
    private readonly AndroidJniThread _jni = new();
    private readonly AppEventHub _events;
    private readonly Lock _pendingLock = new();
    private readonly Dictionary<int, TaskCompletionSource<bool>> _pendingConsents = [];
    private readonly Callable _onMediaCommand;
    private readonly Callable _onAudioFocus;
    private readonly Callable _onPermission;
    private readonly Callable _onConsent;
    private readonly Callable _onServiceState;
    private readonly Callable _onBrowse;
    private readonly Callable _onPlayRequest;
    private readonly bool _browseConnected;
    private TaskCompletionSource<PermissionStatus>? _pendingPermission;
    private int _nextRequestId = 0x4D50; // "MP": evita colisiones con otros requestCode de la actividad.
    private bool _disposed;

    public AndroidPluginBridge(GodotObject plugin, AppEventHub events)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(events);
        _plugin = plugin;
        _events = events;
        _onMediaCommand = Callable.From<int, int, double>(OnMediaCommand);
        _onAudioFocus = Callable.From<int>(OnAudioFocusChanged);
        _onPermission = Callable.From<int>(OnPermissionResult);
        _onConsent = Callable.From<int, bool>(OnConsentResult);
        _onServiceState = Callable.From<bool>(OnServiceStateChanged);
        _plugin.Connect(AndroidPluginContract.Signals.MediaCommand, _onMediaCommand);
        _plugin.Connect(AndroidPluginContract.Signals.AudioFocusChanged, _onAudioFocus);
        _plugin.Connect(AndroidPluginContract.Signals.PermissionResult, _onPermission);
        _plugin.Connect(AndroidPluginContract.Signals.ConsentResult, _onConsent);
        _plugin.Connect(AndroidPluginContract.Signals.ServiceStateChanged, _onServiceState);

        // Navegador multimedia (Android Auto, 1.1.0). Si el AAR exportado fuera anterior, no existen: se omiten.
        _onBrowse = Callable.From<int, string>(OnBrowseRequest);
        _onPlayRequest = Callable.From<int, string>(OnPlayRequest);
        if (_plugin.HasSignal(AndroidPluginContract.Signals.BrowseRequest) && _plugin.HasSignal(AndroidPluginContract.Signals.PlayRequest))
        {
            _plugin.Connect(AndroidPluginContract.Signals.BrowseRequest, _onBrowse);
            _plugin.Connect(AndroidPluginContract.Signals.PlayRequest, _onPlayRequest);
            _browseConnected = true;
        }

        ApiLevel = CallPlugin(s_getApiLevel).AsInt32();
    }

    public int ApiLevel { get; }

    public bool IsServiceRunning { get; private set; }

    /// <summary>Intenta obtener el singleton del plugin. Devuelve <c>null</c> en desktop o si no está exportado.</summary>
    public static AndroidPluginBridge? TryCreate(AppEventHub events)
    {
        if (!OS.GetName().Equals("Android", StringComparison.Ordinal) || !Engine.HasSingleton(AndroidPluginContract.SingletonName))
        {
            return null;
        }

        return new AndroidPluginBridge(Engine.GetSingleton(AndroidPluginContract.SingletonName), events);
    }

    public string GetNativeLibraryDir() => CallPlugin(s_getNativeLibraryDir).AsString();

    public string GetApkPath() => CallPlugin(s_getApkPath).AsString();

    /// <summary>"" si el plugin cargó libe_sqlite3.so desde Java; si no, el error.</summary>
    public string GetSqliteLoadError() => CallPlugin(s_getSqliteLoadError).AsString();

    /// <summary>Estado de la salida de audio y sus últimas reconexiones, para «Copiar diagnóstico».</summary>
    public string GetAudioOutputInfo() => CallPlugin(s_getAudioOutputInfo).AsString();

    public bool StartPlaybackService() => CallPlugin(s_startService).AsBool();

    public void StopPlaybackService() => CallPlugin(s_stopService);

    public void SetKeepAudioAlive(bool enabled) => CallPlugin(s_setKeepAlive, [enabled]);

    public void UpdateMetadata(string title, string artist, string album, long durationMs, byte[] artwork) =>
        CallPlugin(s_updateMetadata, [title, artist, album, durationMs, artwork]);

    public void UpdatePlaybackState(int state, long positionMs, double speed) =>
        CallPlugin(s_updateState, [state, positionMs, speed]);

    /// <summary>Android Auto pide los hijos de un nodo: (requestId, parentId). Llega por el hilo de Godot.</summary>
    public event Action<int, string>? BrowseRequested;

    /// <summary>Petición de reproducir un elemento o una búsqueda: (tipo, valor).</summary>
    public event Action<int, string>? PlayRequested;

    /// <summary>Responde a <see cref="BrowseRequested"/>. Los cuatro arrays van en paralelo.</summary>
    public void ProvideChildren(int requestId, string[] ids, string[] titles, string[] subtitles, int[] flags) =>
        CallPlugin(s_provideChildren, [requestId, ids, titles, subtitles, flags]);

    public void NotifyCatalogChanged(string parentId) => CallPlugin(s_notifyCatalog, [parentId]);

    public bool RequestAudioFocus() => CallPlugin(s_requestFocus).AsBool();

    public void AbandonAudioFocus() => CallPlugin(s_abandonFocus);

    public void OpenAppSettings() => CallPlugin(s_openSettings);

    public PermissionStatus GetAudioPermissionStatus() => (PermissionStatus)CallPlugin(s_permissionStatus).AsInt32();

    public Task<PermissionStatus> RequestAudioPermissionAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<PermissionStatus> tcs;
        lock (_pendingLock)
        {
            if (_pendingPermission is { } existing)
            {
                return existing.Task;
            }

            tcs = new TaskCompletionSource<PermissionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingPermission = tcs;
        }

        cancellationToken.Register(static s => ((TaskCompletionSource<PermissionStatus>)s!).TrySetCanceled(), tcs);
        int immediate = CallPlugin(s_requestPermission).AsInt32();
        if (immediate == (int)PermissionStatus.Granted)
        {
            CompletePermission(PermissionStatus.Granted);
        }

        return tcs.Task;
    }

    /// <summary>Lanza el diálogo de consentimiento por lote (Android 11+) y espera la respuesta del usuario.</summary>
    public Task<bool> RequestConsentAsync(string[] contentUris, bool forDelete, CancellationToken cancellationToken)
    {
        int requestId = NextRequestId();
        Task<bool> wait = RegisterConsent(requestId, cancellationToken);
        bool launched = CallPlugin(forDelete ? s_requestDeleteConsent : s_requestWriteConsent, [contentUris, requestId]).AsBool();
        if (!launched)
        {
            CompleteConsent(requestId, false);
        }

        return wait;
    }

    /// <summary>Devuelve (id, contentUri) de MediaStore para una ruta, o (0, null) si no está indexada.</summary>
    public (long Id, string? Uri) FindMediaStoreEntry(string path)
    {
        string json = CallPlugin(s_findEntry, [path]).AsString();
        if (string.IsNullOrEmpty(json))
        {
            return (0, null);
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            System.Text.Json.JsonElement root = doc.RootElement;
            long id = root.GetProperty("id").GetInt64();
            string? uri = root.GetProperty("uri").GetString();
            return (id, uri);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (0, null);
        }
    }

    public string GetMediaPath(string contentUri) => CallPlugin(s_getMediaPath, [contentUri]).AsString();

    public int DeleteMedia(string contentUri, int requestId) => CallPlugin(s_deleteMedia, [contentUri, requestId]).AsInt32();

    public int RenameMedia(string contentUri, string newDisplayName, int requestId) => CallPlugin(s_renameMedia, [contentUri, newDisplayName, requestId]).AsInt32();

    public int MoveMedia(string contentUri, string destinationDirectory, int requestId) => CallPlugin(s_moveMedia, [contentUri, destinationDirectory, requestId]).AsInt32();

    /// <summary>Sustituye el contenido del elemento MediaStore por el fichero local indicado (modo "rwt").</summary>
    public int OverwriteMedia(string contentUri, string sourcePath, int requestId) => CallPlugin(s_overwriteMedia, [contentUri, sourcePath, requestId]).AsInt32();

    public void ScanFiles(string[] paths) => CallPlugin(s_scanFiles, [paths]);

    public string GetStorageVolumesJson() => OnMainThread(() => CallPlugin(s_getVolumes).AsString());

    /// <summary>Página del índice de audio de MediaStore: JSON <c>[{"id","path","size","modified","duration"}]</c>.</summary>
    public string QueryMediaStoreAudio(int offset, int limit) => OnMainThread(() => CallPlugin(s_queryAudio, [offset, limit]).AsString());

    /// <summary>
    /// Hilo principal de Godot para las llamadas que se hacen desde el escáner o el arranque (hilos del pool).
    /// Las llamadas JNI desde hilos adjuntados por Godot funcionan, pero el hilo principal es el camino que
    /// usa el propio motor y el único probado en dispositivos; si en 10 s no se atiende (p. ej. app en pausa),
    /// se llama directamente. No es un hot-path.
    /// </summary>
    public IMainThreadDispatcher? Dispatcher { get; set; }

    private T OnMainThread<T>(Func<T> call)
    {
        IMainThreadDispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.IsMainThread)
        {
            return call();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(() =>
        {
            try
            {
                tcs.TrySetResult(call());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        if (tcs.Task.Wait(TimeSpan.FromSeconds(10)))
        {
            return tcs.Task.Result;
        }

        Logger.Warning(LogCategory.Platform, "El hilo principal no atendió la llamada al plugin en 10 s: se llama desde el hilo JNI.");
        return AndroidJniThread.MustMarshal ? _jni.Invoke(call) : call();
    }

    /// <summary>
    /// Llama al plugin. Desde un hilo del pool la llamada pasa al hilo JNI dedicado (ver <see cref="AndroidJniThread"/>);
    /// desde el hilo principal, el de audio u otros hilos propios va directa.
    /// </summary>
    private Variant CallPlugin(StringName method, params Variant[] args)
    {
        if (!AndroidJniThread.MustMarshal)
        {
            return _plugin.Call(method, args);
        }

        return _jni.Invoke(() => _plugin.Call(method, args));
    }

    public int NextRequestId() => Interlocked.Increment(ref _nextRequestId) & 0xFFFF;

    /// <summary>Registra la espera de un <c>consent_result</c> antes de lanzar la operación que lo provoca.</summary>
    public Task<bool> RegisterConsent(int requestId, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingLock)
        {
            _pendingConsents[requestId] = tcs;
        }

        cancellationToken.Register(() =>
        {
            lock (_pendingLock)
            {
                _pendingConsents.Remove(requestId);
            }

            tcs.TrySetCanceled();
        });
        return tcs.Task;
    }

    public void CancelConsent(int requestId) => CompleteConsent(requestId, false);

    private void OnMediaCommand(int command, int source, double argumentSeconds)
    {
        if (command is <= 0 or > (int)MediaCommand.Mute)
        {
            return;
        }

        var src = source == (int)MediaCommandSource.HeadsetOrBluetooth ? MediaCommandSource.HeadsetOrBluetooth : MediaCommandSource.AndroidMediaSession;
        _events.MediaCommands.Publish(new MediaCommandEvent((MediaCommand)command, src, argumentSeconds));
    }

    private void OnBrowseRequest(int requestId, string parentId) => BrowseRequested?.Invoke(requestId, parentId ?? string.Empty);

    private void OnPlayRequest(int kind, string value) => PlayRequested?.Invoke(kind, value ?? string.Empty);

    private void OnAudioFocusChanged(int change)
    {
        if (change is < 0 or > (int)AudioFocusChange.BecomingNoisy)
        {
            return;
        }

        _events.AudioFocus.Publish(new AudioFocusChangedEvent((AudioFocusChange)change));
    }

    private void OnPermissionResult(int status)
    {
        var result = (PermissionStatus)status;
        CompletePermission(result);
        _events.PermissionChanged.Publish(new PermissionChangedEvent(result));
    }

    private void CompletePermission(PermissionStatus status)
    {
        TaskCompletionSource<PermissionStatus>? tcs;
        lock (_pendingLock)
        {
            tcs = _pendingPermission;
            _pendingPermission = null;
        }

        tcs?.TrySetResult(status);
    }

    private void OnConsentResult(int requestId, bool granted) => CompleteConsent(requestId, granted);

    private void CompleteConsent(int requestId, bool granted)
    {
        TaskCompletionSource<bool>? tcs;
        lock (_pendingLock)
        {
            _pendingConsents.Remove(requestId, out tcs);
        }

        tcs?.TrySetResult(granted);
    }

    private void OnServiceStateChanged(bool running)
    {
        IsServiceRunning = running;
        Logger.Info(LogCategory.Platform, $"Playback service running={running}");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _jni.Dispose();
        if (GodotObject.IsInstanceValid(_plugin))
        {
            _plugin.Disconnect(AndroidPluginContract.Signals.MediaCommand, _onMediaCommand);
            _plugin.Disconnect(AndroidPluginContract.Signals.AudioFocusChanged, _onAudioFocus);
            _plugin.Disconnect(AndroidPluginContract.Signals.PermissionResult, _onPermission);
            _plugin.Disconnect(AndroidPluginContract.Signals.ConsentResult, _onConsent);
            _plugin.Disconnect(AndroidPluginContract.Signals.ServiceStateChanged, _onServiceState);
            if (_browseConnected)
            {
                _plugin.Disconnect(AndroidPluginContract.Signals.BrowseRequest, _onBrowse);
                _plugin.Disconnect(AndroidPluginContract.Signals.PlayRequest, _onPlayRequest);
            }
        }

        lock (_pendingLock)
        {
            foreach (TaskCompletionSource<bool> tcs in _pendingConsents.Values)
            {
                tcs.TrySetResult(false);
            }

            _pendingConsents.Clear();
            _pendingPermission?.TrySetResult(PermissionStatus.Unknown);
            _pendingPermission = null;
        }
    }
}
