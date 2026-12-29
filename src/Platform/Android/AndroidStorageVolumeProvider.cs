using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Volúmenes de Android vía <c>StorageManager.getStorageVolumes()</c> (memoria interna + tarjetas SD +
/// USB OTG). El plugin devuelve JSON: <c>[{"path","name","primary","removable","writable","total","free"}]</c>.
/// </summary>
public sealed class AndroidStorageVolumeProvider(AndroidPluginBridge plugin) : IStorageVolumeProvider
{
    private readonly AndroidPluginBridge _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));

    public IReadOnlyList<StorageVolume> GetVolumes()
    {
        var volumes = new List<StorageVolume>(4);
        string json = _plugin.GetStorageVolumesJson();
        if (string.IsNullOrEmpty(json))
        {
            return volumes;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            foreach (JsonElement e in doc.RootElement.EnumerateArray())
            {
                string? path = e.TryGetProperty("path", out JsonElement p) ? p.GetString() : null;
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                bool primary = e.TryGetProperty("primary", out JsonElement pr) && pr.ValueKind == JsonValueKind.True;
                bool removable = e.TryGetProperty("removable", out JsonElement r) && r.ValueKind == JsonValueKind.True;
                bool usb = e.TryGetProperty("usb", out JsonElement u) && u.ValueKind == JsonValueKind.True;
                StorageVolumeKind kind = primary ? StorageVolumeKind.Internal : usb ? StorageVolumeKind.Usb : removable ? StorageVolumeKind.RemovableSd : StorageVolumeKind.Unknown;
                volumes.Add(new StorageVolume(
                    path,
                    e.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? path : path,
                    kind,
                    removable,
                    e.TryGetProperty("writable", out JsonElement w) && w.ValueKind == JsonValueKind.True,
                    e.TryGetProperty("total", out JsonElement t) && t.TryGetInt64(out long total) ? total : 0,
                    e.TryGetProperty("free", out JsonElement f) && f.TryGetInt64(out long free) ? free : 0));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // JSON inesperado: se devuelve lo que se haya podido leer.
        }

        return volumes;
    }

    /// <summary>
    /// Primer escaneo en Android: pregunta a MediaStore dónde hay audio (en todos los volúmenes, también la
    /// SD) y vigila esas carpetas de primer nivel. Antes solo se vigilaba <c>/Music</c> de cada volumen (o la
    /// raíz si no existía), así que la música de Download, de carpetas propias o de la SD no aparecía.
    /// Si MediaStore no responde o está vacío, se usan las carpetas sugeridas.
    /// </summary>
    public IReadOnlyList<string> DiscoverMusicDirectories()
    {
        IReadOnlyList<StorageVolume> volumes = GetVolumes();
        var roots = new List<string>(volumes.Count);
        foreach (StorageVolume v in volumes)
        {
            roots.Add(v.RootPath);
        }

        var paths = new List<string>(1024);
        const int Page = 2000;
        try
        {
            for (int offset = 0; offset < 200_000; offset += Page)
            {
                string json = _plugin.QueryMediaStoreAudio(offset, Page);
                using JsonDocument doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
                int count = 0;
                foreach (JsonElement e in doc.RootElement.EnumerateArray())
                {
                    count++;
                    if (e.TryGetProperty("path", out JsonElement p) && p.GetString() is { Length: > 0 } path)
                    {
                        paths.Add(path);
                    }
                }

                if (count < Page)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            Logger.Warning(LogCategory.Storage, $"MediaStore no disponible para descubrir carpetas: {ex.Message}");
        }

        IReadOnlyList<string> found = MusicDirectoryDiscovery.TopLevelDirectories(roots, paths);
        Logger.Info(LogCategory.Storage, $"MediaStore: {paths.Count} audios en {found.Count} carpetas de primer nivel");
        return found.Count > 0 ? found : GetDefaultMusicDirectories();
    }

    public IReadOnlyList<string> GetDefaultMusicDirectories()
    {
        var result = new List<string>(4);
        foreach (StorageVolume volume in GetVolumes())
        {
            string music = Path.Join(volume.RootPath, "Music");
            result.Add(Directory.Exists(music) ? music : volume.RootPath);
        }

        return result;
    }
}
