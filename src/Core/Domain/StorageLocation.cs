using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>
/// Ubicación física de una pista. En Android con Scoped Storage la ruta puede no ser escribible
/// directamente: <see cref="ContentUri"/> y <see cref="MediaStoreId"/> identifican el elemento en
/// <c>MediaStore</c> para solicitar consentimiento de escritura/borrado.
/// </summary>
public readonly record struct StorageLocation(
    string FilePath,
    string? ContentUri,
    long MediaStoreId,
    StorageVolumeKind VolumeKind)
{
    public static StorageLocation FromPath(string path, StorageVolumeKind kind = StorageVolumeKind.Unknown) =>
        new(path, null, 0, kind);

    public bool HasMediaStoreIdentity => MediaStoreId > 0 && !string.IsNullOrEmpty(ContentUri);

    public ReadOnlySpan<char> FileName => System.IO.Path.GetFileName(FilePath.AsSpan());

    public ReadOnlySpan<char> FileNameWithoutExtension => System.IO.Path.GetFileNameWithoutExtension(FilePath.AsSpan());

    public ReadOnlySpan<char> Extension => System.IO.Path.GetExtension(FilePath.AsSpan());
}

/// <summary>Volumen de almacenamiento detectado (memoria interna, SD, USB, carpeta personalizada).</summary>
public sealed record StorageVolume(
    string RootPath,
    string DisplayName,
    StorageVolumeKind Kind,
    bool IsRemovable,
    bool IsWritable,
    long TotalBytes,
    long FreeBytes);

/// <summary>Carpeta monitorizada por el escáner de biblioteca.</summary>
public sealed record LibraryFolder(
    LibraryFolderId Id,
    string Path,
    StorageVolumeKind VolumeKind,
    bool IsEnabled,
    bool IsRecursive,
    DateTime AddedUtc,
    DateTime? LastScannedUtc);

/// <summary>Firma de un fichero ya indexado: si coincide, el escáner no relee sus metadatos.</summary>
public readonly record struct FileSignature(TrackId Id, long SizeBytes, long ModifiedUtcTicks, LibraryFolderId FolderId);
