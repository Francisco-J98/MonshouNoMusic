using System.Collections.Generic;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Core.Contracts.Storage;

/// <summary>Detecta volúmenes de almacenamiento (interno, SD, USB) y carpetas de música por defecto.</summary>
public interface IStorageVolumeProvider
{
    IReadOnlyList<StorageVolume> GetVolumes();

    /// <summary>Carpetas sugeridas para el primer escaneo (Música del usuario, /Music de cada volumen…).</summary>
    IReadOnlyList<string> GetDefaultMusicDirectories();

    /// <summary>
    /// Carpetas para el primer escaneo, buscando dónde hay música de verdad. Puede ser lento (consulta el
    /// índice multimedia del sistema): llamar fuera del hilo principal. Por defecto, las sugeridas.
    /// </summary>
    IReadOnlyList<string> DiscoverMusicDirectories() => GetDefaultMusicDirectories();
}
