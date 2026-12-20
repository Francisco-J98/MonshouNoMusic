using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.UI.Shell;

/// <summary>Traducción de <see cref="ErrorCode"/> a mensajes comprensibles para el usuario.</summary>
public static class UserMessages
{
    public static string For(ErrorCode code) => code switch
    {
        ErrorCode.None => "Hecho",
        ErrorCode.Cancelled => "Operación cancelada",
        ErrorCode.FileNotFound => "El archivo ya no existe",
        ErrorCode.DirectoryNotFound => "La carpeta no existe",
        ErrorCode.AccessDenied or ErrorCode.PermissionDenied => "Permiso denegado",
        ErrorCode.UserConsentRequired => "Android necesita tu confirmación",
        ErrorCode.UserConsentDenied => "No se concedió el permiso",
        ErrorCode.DestinationExists => "Ya existe un archivo con ese nombre",
        ErrorCode.InvalidFileName => "Nombre de archivo no válido",
        ErrorCode.PathTooLong => "La ruta es demasiado larga",
        ErrorCode.DiskFull => "No queda espacio en el almacenamiento",
        ErrorCode.FileInUse => "El archivo está en uso (¿se está reproduciendo?)",
        ErrorCode.VolumeUnavailable => "La tarjeta o unidad no está disponible",
        ErrorCode.UnsupportedFormat => "Formato no compatible",
        ErrorCode.CorruptFile or ErrorCode.TruncatedFile => "El archivo está dañado",
        ErrorCode.MetadataWriteFailed => "No se pudieron guardar las etiquetas",
        ErrorCode.ArtworkInvalid => "La imagen no es válida",
        ErrorCode.DatabaseError or ErrorCode.DatabaseCorrupt => "Error de la base de datos",
        ErrorCode.PluginUnavailable => "Función no disponible en este dispositivo",
        ErrorCode.NotSupported => "No compatible",
        _ => "Algo salió mal",
    };
}
