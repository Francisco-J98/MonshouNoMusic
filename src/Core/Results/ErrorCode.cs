namespace MonshouNoMusic.Core.Results;

/// <summary>Códigos de error del dominio (sin excepciones en flujos esperables).</summary>
public enum ErrorCode : ushort
{
    None = 0,

    // Genéricos
    Unknown = 1,
    InvalidArgument = 2,
    NotSupported = 3,
    Cancelled = 4,
    Timeout = 5,
    InvalidState = 6,

    // Ficheros
    FileNotFound = 100,
    DirectoryNotFound = 101,
    AccessDenied = 102,
    /// <summary>Android Scoped Storage: requiere confirmación del usuario vía MediaStore.</summary>
    UserConsentRequired = 103,
    UserConsentDenied = 104,
    DestinationExists = 105,
    InvalidFileName = 106,
    PathTooLong = 107,
    DiskFull = 108,
    FileInUse = 109,
    IoError = 110,
    VolumeUnavailable = 111,

    // Audio / formato
    UnsupportedFormat = 200,
    CorruptFile = 201,
    TruncatedFile = 202,
    DecoderFailure = 203,
    AudioDeviceUnavailable = 204,

    // Metadatos
    MetadataReadFailed = 300,
    MetadataWriteFailed = 301,
    ArtworkInvalid = 302,

    // Base de datos
    DatabaseError = 400,
    DatabaseCorrupt = 401,
    MigrationFailed = 402,

    // Plataforma
    PermissionDenied = 500,
    PluginUnavailable = 501,
}
