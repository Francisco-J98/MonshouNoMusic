namespace MonshouNoMusic.Platform.Abstractions;

/// <summary>
/// Contrato de nombres entre C# y el plugin Android v2 (Kotlin) que se entrega en Fase 2.
/// Centralizar los nombres evita strings mágicos dispersos y permite cachear <c>StringName</c>.
/// El plugin se expone como singleton de Engine con <see cref="SingletonName"/>.
/// </summary>
public static class AndroidPluginContract
{
    /// <summary>Nombre del singleton registrado por el plugin (<c>Engine.HasSingleton</c>).</summary>
    public const string SingletonName = "MonshouNoMusicAndroid";

    public static class Methods
    {
        public const string GetApiLevel = "getApiLevel";
        public const string GetDisplayDensity = "getDisplayDensity";
        public const string OpenAppSettings = "openAppSettings";
        public const string MoveTaskToBack = "moveTaskToBack";
        public const string StartPlaybackService = "startPlaybackService";
        public const string StopPlaybackService = "stopPlaybackService";
        public const string UpdateMetadata = "updateMetadata";
        public const string UpdatePlaybackState = "updatePlaybackState";
        public const string RequestAudioFocus = "requestAudioFocus";
        public const string AbandonAudioFocus = "abandonAudioFocus";
        public const string GetAudioPermissionStatus = "getAudioPermissionStatus";
        public const string RequestAudioPermission = "requestAudioPermission";
        public const string RequestWriteConsent = "requestWriteConsent";
        public const string RequestDeleteConsent = "requestDeleteConsent";
        public const string GetStorageVolumes = "getStorageVolumes";
        public const string QueryMediaStoreAudio = "queryMediaStoreAudio";

        public const string GetApkPath = "getApkPath";

        public const string GetSqliteLoadError = "getSqliteLoadError";
        public const string GetAudioOutputInfo = "getAudioOutputInfo";
        public const string GetNativeLibraryDir = "getNativeLibraryDir";
        public const string SetKeepAudioAlive = "setKeepAudioAlive";
        public const string FindMediaStoreEntry = "findMediaStoreEntry";
        public const string GetMediaPath = "getMediaPath";
        public const string DeleteMedia = "deleteMedia";
        public const string RenameMedia = "renameMedia";
        public const string MoveMedia = "moveMedia";
        public const string ScanFiles = "scanFiles";
        public const string OverwriteMedia = "overwriteMedia";
        public const string ProvideChildren = "provideChildren";
        public const string NotifyCatalogChanged = "notifyCatalogChanged";
    }

    /// <summary>Códigos devueltos por las operaciones MediaStore del plugin.</summary>
    public static class MediaOpStatus
    {
        public const int Ok = 0;
        /// <summary>Se lanzó el diálogo del sistema; esperar <see cref="Signals.ConsentResult"/> y reintentar.</summary>
        public const int ConsentLaunched = 1;
        public const int Failed = 2;
        public const int InvalidDestination = 3;
        public const int NotFound = 4;
        public const int DestinationExists = 5;
    }

    /// <summary>Tipo de petición de reproducción externa (Codes.PLAY_REQUEST_* en Kotlin).</summary>
    public static class PlayRequestKind
    {
        public const int MediaId = 0;
        public const int Search = 1;
    }

    /// <summary>Bits de cada elemento del catálogo (Codes.ITEM_* en Kotlin).</summary>
    public static class BrowseFlags
    {
        public const int Browsable = 1;
        public const int Playable = 2;
    }

    public static class Signals
    {
        public const string MediaCommand = "media_command";
        public const string AudioFocusChanged = "audio_focus_changed";
        public const string PermissionResult = "permission_result";
        public const string ConsentResult = "consent_result";
        public const string ServiceStateChanged = "service_state_changed";

        /// <summary>Android Auto pide los elementos de un nodo del catálogo: (requestId, parentId).</summary>
        public const string BrowseRequest = "browse_request";

        /// <summary>Android Auto o el asistente piden reproducir: (<see cref="PlayRequestKind"/>, valor).</summary>
        public const string PlayRequest = "play_request";
    }
}
