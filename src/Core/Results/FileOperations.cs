using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Results;

public enum FileOperationKind : byte
{
    Delete = 0,
    Move = 1,
    Rename = 2,
    WriteMetadata = 3,
    Copy = 4,
}

/// <summary>Petición de operación física sobre un fichero de música.</summary>
public sealed record FileOperationRequest(
    FileOperationKind Kind,
    TrackId TrackId,
    StorageLocation Source,
    string? DestinationPath);

/// <summary>
/// Resultado de una operación física. Si <see cref="Result.Error"/> es
/// <see cref="ErrorCode.UserConsentRequired"/>, la capa de plataforma ya lanzó el diálogo
/// del sistema (MediaStore <c>createDeleteRequest</c>/<c>createWriteRequest</c>) y la operación
/// debe reintentarse cuando llegue la confirmación.
/// </summary>
public readonly record struct FileOperationOutcome(FileOperationRequest Request, Result Result, StorageLocation? NewLocation);
