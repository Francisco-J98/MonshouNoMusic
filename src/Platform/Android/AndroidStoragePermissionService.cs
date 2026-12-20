using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Permisos de almacenamiento en Android:
/// <list type="bullet">
/// <item>API 33+: <c>READ_MEDIA_AUDIO</c> (+ <c>POST_NOTIFICATIONS</c> para la notificación de reproducción).</item>
/// <item>API 24–32: <c>READ_EXTERNAL_STORAGE</c>; API ≤ 28 además <c>WRITE_EXTERNAL_STORAGE</c>.</item>
/// <item>Modificar/borrar ficheros de otras apps (API 29+): consentimiento por lote vía MediaStore.</item>
/// </list>
/// </summary>
public sealed class AndroidStoragePermissionService(AndroidPluginBridge plugin, string appDataDirectory) : IStoragePermissionService
{
    private readonly AndroidPluginBridge _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
    private readonly string _appDataDirectory = appDataDirectory ?? string.Empty;

    public PermissionStatus GetAudioReadStatus() => _plugin.GetAudioPermissionStatus();

    public Task<PermissionStatus> RequestAudioReadAsync(CancellationToken cancellationToken) => _plugin.RequestAudioPermissionAsync(cancellationToken);

    /// <summary>
    /// Directo si: API ≤ 28 (almacenamiento legado con WRITE_EXTERNAL_STORAGE) o el fichero está en el
    /// directorio privado de la app. En el resto se usa MediaStore (que no pide diálogo si la app es la propietaria).
    /// </summary>
    public bool CanModifyDirectly(in StorageLocation location) =>
        _plugin.ApiLevel <= 28 ||
        (_appDataDirectory.Length > 0 && location.FilePath.StartsWith(_appDataDirectory, StringComparison.Ordinal));

    public async Task<Result> RequestModificationConsentAsync(IReadOnlyList<StorageLocation> locations, bool forDelete, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locations);
        if (_plugin.ApiLevel < 30 || locations.Count == 0)
        {
            // API 29 no tiene consentimiento por lote: cada operación lo gestiona con RecoverableSecurityException.
            return Result.Ok;
        }

        var uris = new List<string>(locations.Count);
        foreach (StorageLocation location in locations)
        {
            string? uri = location.ContentUri;
            if (string.IsNullOrEmpty(uri))
            {
                uri = _plugin.FindMediaStoreEntry(location.FilePath).Uri;
            }

            if (!string.IsNullOrEmpty(uri))
            {
                uris.Add(uri);
            }
        }

        if (uris.Count == 0)
        {
            return Result.Fail(ErrorCode.FileNotFound, "no MediaStore entries");
        }

        // Nota: con forDelete=true, al aceptar el diálogo el propio sistema borra los ficheros.
        bool granted = await _plugin.RequestConsentAsync(uris.ToArray(), forDelete, cancellationToken).ConfigureAwait(false);
        return granted ? Result.Ok : Result.Fail(ErrorCode.UserConsentDenied);
    }
}
