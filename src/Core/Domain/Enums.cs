namespace MonshouNoMusic.Core.Domain;

/// <summary>Formatos de audio soportados por el pipeline.</summary>
public enum AudioFormat : byte
{
    Unknown = 0,
    /// <summary>MPEG-1/2 Layer III — decodificado por <c>AudioStreamMP3</c> nativo.</summary>
    Mp3 = 1,
    /// <summary>Ogg Vorbis — decodificado por <c>AudioStreamOggVorbis</c> nativo.</summary>
    OggVorbis = 2,
    /// <summary>RIFF/WAVE PCM — <c>AudioStreamWAV</c> nativo.</summary>
    Wav = 3,
    /// <summary>FLAC — decodificador C# streaming sobre <c>AudioStreamGenerator</c>.</summary>
    Flac = 4,
}

/// <summary>Estrategia de reproducción según formato.</summary>
public enum DecoderBackend : byte
{
    None = 0,
    /// <summary>Stream nativo de Godot (mínimo overhead).</summary>
    NativeGodotStream = 1,
    /// <summary>Decodificador C# + <c>AudioStreamGenerator</c> + RingBuffer.</summary>
    ManagedStreaming = 2,
}

public enum PlaybackState : byte
{
    Stopped = 0,
    Loading = 1,
    Playing = 2,
    Paused = 3,
    Buffering = 4,
    Error = 5,
}

public enum RepeatMode : byte
{
    Off = 0,
    All = 1,
    One = 2,
}

public enum ShuffleMode : byte
{
    Off = 0,
    On = 1,
}

public enum ReplayGainMode : byte
{
    Off = 0,
    Track = 1,
    Album = 2,
    /// <summary>Album si la cola es un álbum completo, Track en otro caso.</summary>
    Smart = 3,
}

/// <summary>Comandos de transporte unificados (UI, notificación Android, teclas multimedia, AVRCP, bandeja).</summary>
public enum MediaCommand : byte
{
    None = 0,
    Play = 1,
    Pause = 2,
    TogglePlayPause = 3,
    Stop = 4,
    Next = 5,
    Previous = 6,
    SeekTo = 7,
    SeekRelative = 8,
    ToggleShuffle = 9,
    CycleRepeat = 10,
    VolumeUp = 11,
    VolumeDown = 12,
    Mute = 13,
}

/// <summary>Origen de un comando multimedia (para telemetría local y decisiones de foco).</summary>
public enum MediaCommandSource : byte
{
    UserInterface = 0,
    AndroidMediaSession = 1,
    HeadsetOrBluetooth = 2,
    DesktopMediaKey = 3,
    SystemTray = 4,
    Internal = 5,
}

/// <summary>Cambio de foco de audio (Android AudioFocus / equivalentes desktop).</summary>
public enum AudioFocusChange : byte
{
    Gained = 0,
    LostPermanent = 1,
    LostTransient = 2,
    LostTransientCanDuck = 3,
    /// <summary>Auriculares desconectados (ACTION_AUDIO_BECOMING_NOISY).</summary>
    BecomingNoisy = 4,
}

public enum StorageVolumeKind : byte
{
    Unknown = 0,
    Internal = 1,
    RemovableSd = 2,
    Usb = 3,
    Custom = 4,
}

public enum PlatformKind : byte
{
    Unknown = 0,
    Windows = 1,
    Linux = 2,
    MacOS = 3,
    Android = 4,
}

public enum ThemeMode : byte
{
    /// <summary>Negro puro #000000 (pantallas AMOLED).</summary>
    AmoledBlack = 0,
    /// <summary>Pizarra #121212.</summary>
    Slate = 1,
    Light = 2,
    /// <summary>Sigue la preferencia del sistema (<c>DisplayServer.IsDarkMode()</c>).</summary>
    System = 3,
    /// <summary>Estelar (1.0.6): azul noche profundo con un campo de estrellas tenue.</summary>
    Stellar = 4,
}

public enum OrientationPreference : byte
{
    /// <summary>Rotación automática por sensores.</summary>
    Auto = 0,
    ForcePortrait = 1,
    ForceLandscape = 2,
    /// <summary>Modo coche: apaisado, controles grandes.</summary>
    CarMode = 3,
}

/// <summary>Disposición de UI efectiva tras resolver orientación y tamaño.</summary>
public enum LayoutMode : byte
{
    Portrait = 0,
    Landscape = 1,
    DesktopMultiPanel = 2,
    Car = 3,
}

/// <summary>Campos ordenables/filtrables de la biblioteca.</summary>
public enum TrackField : byte
{
    Title = 0,
    Artist = 1,
    AlbumArtist = 2,
    Album = 3,
    Genre = 4,
    Year = 5,
    TrackNumber = 6,
    DiscNumber = 7,
    Duration = 8,
    DateAdded = 9,
    LastPlayed = 10,
    PlayCount = 11,
    Rating = 12,
    FilePath = 13,
    Format = 14,
    BitrateKbps = 15,
    SampleRate = 16,
}

public enum SortDirection : byte
{
    Ascending = 0,
    Descending = 1,
}

public enum PlaylistKind : byte
{
    Manual = 0,
    Smart = 1,
}

public enum SmartRuleOperator : byte
{
    Equals = 0,
    NotEquals = 1,
    Contains = 2,
    NotContains = 3,
    StartsWith = 4,
    GreaterThan = 5,
    LessThan = 6,
    InLastDays = 7,
}

public enum SmartMatchMode : byte
{
    All = 0,
    Any = 1,
}

/// <summary>Estado de un permiso de plataforma.</summary>
public enum PermissionStatus : byte
{
    Unknown = 0,
    Granted = 1,
    Denied = 2,
    /// <summary>Denegado permanentemente: solo puede concederse desde Ajustes del sistema.</summary>
    PermanentlyDenied = 3,
    /// <summary>Concedido parcialmente (p. ej. acceso a medios seleccionados en Android 14+).</summary>
    Limited = 4,
}

public enum LibraryScanPhase : byte
{
    Idle = 0,
    Enumerating = 1,
    ReadingMetadata = 2,
    Persisting = 3,
    PruningMissing = 4,
    Completed = 5,
    Cancelled = 6,
    Failed = 7,
}
