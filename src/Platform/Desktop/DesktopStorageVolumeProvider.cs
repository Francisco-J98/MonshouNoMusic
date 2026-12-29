using System;
using System.Collections.Generic;
using System.IO;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Utils.IO;
using Environment = System.Environment;

namespace MonshouNoMusic.Platform.Desktop;

/// <summary>
/// Volúmenes en desktop: unidades listas de <see cref="DriveInfo"/> filtrando sistemas de ficheros
/// virtuales (proc, sysfs, tmpfs…). Carpetas por defecto: "Música" del usuario (incluida
/// <c>XDG_MUSIC_DIR</c> en Linux) y <c>/Music</c> de unidades extraíbles.
/// </summary>
public sealed class DesktopStorageVolumeProvider : IStorageVolumeProvider
{
    private static readonly string[] s_virtualFileSystems =
    [
        "proc", "sysfs", "tmpfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "overlay", "squashfs", "autofs",
        "mqueue", "hugetlbfs", "debugfs", "tracefs", "securityfs", "pstore", "bpf", "configfs", "fusectl",
        "binfmt_misc", "ramfs", "efivarfs", "nsfs", "devfs", "fuse.portal", "fuse.gvfsd-fuse", "rpc_pipefs",
    ];

    public IReadOnlyList<StorageVolume> GetVolumes()
    {
        var volumes = new List<StorageVolume>(8);
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return volumes;
        }

        foreach (DriveInfo drive in drives)
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is DriveType.CDRom or DriveType.Ram or DriveType.NoRootDirectory)
                {
                    continue;
                }

                if (Array.IndexOf(s_virtualFileSystems, drive.DriveFormat) >= 0 || IsSystemMount(drive.RootDirectory.FullName))
                {
                    continue;
                }

                bool removable = drive.DriveType == DriveType.Removable || IsRemovableMountPoint(drive.RootDirectory.FullName);
                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : drive.VolumeLabel;
                volumes.Add(new StorageVolume(
                    drive.RootDirectory.FullName,
                    label,
                    removable ? StorageVolumeKind.Usb : StorageVolumeKind.Internal,
                    removable,
                    SafeFileProbe.IsDirectoryWritable(drive.RootDirectory.FullName),
                    drive.TotalSize,
                    drive.AvailableFreeSpace));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unidad que desaparece durante la consulta: se omite.
            }
        }

        return volumes;
    }

    public IReadOnlyList<string> GetDefaultMusicDirectories()
    {
        var result = new List<string>(4);
        AddIfExists(result, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        if (OperatingSystem.IsLinux())
        {
            AddIfExists(result, ReadXdgMusicDir());
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home))
        {
            AddIfExists(result, Path.Join(home, "Music"));
        }

        foreach (StorageVolume volume in GetVolumes())
        {
            if (volume.IsRemovable)
            {
                AddIfExists(result, Path.Join(volume.RootPath, "Music"));
            }
        }

        return result;
    }

    private static void AddIfExists(List<string> list, string? path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return;
        }

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        foreach (string existing in list)
        {
            if (string.Equals(existing, full, PathUtils.PathComparison))
            {
                return;
            }
        }

        list.Add(full);
    }

    /// <summary>Lee <c>XDG_MUSIC_DIR</c> de <c>~/.config/user-dirs.dirs</c> (formato <c>XDG_MUSIC_DIR="$HOME/Música"</c>).</summary>
    private static string? ReadXdgMusicDir()
    {
        string? fromEnv = Environment.GetEnvironmentVariable("XDG_MUSIC_DIR");
        if (!string.IsNullOrEmpty(fromEnv))
        {
            return fromEnv;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Join(home, ".config");
        string file = Path.Join(config, "user-dirs.dirs");
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            foreach (string line in File.ReadLines(file))
            {
                ReadOnlySpan<char> span = line.AsSpan().Trim();
                if (!span.StartsWith("XDG_MUSIC_DIR=", StringComparison.Ordinal))
                {
                    continue;
                }

                ReadOnlySpan<char> value = span["XDG_MUSIC_DIR=".Length..].Trim('"');
                return value.StartsWith("$HOME", StringComparison.Ordinal) ? string.Concat(home, value[5..]) : value.ToString();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static bool IsSystemMount(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        if (root == "/")
        {
            return false;
        }

        return root.StartsWith("/proc", StringComparison.Ordinal) || root.StartsWith("/sys", StringComparison.Ordinal) ||
               root.StartsWith("/dev", StringComparison.Ordinal) || root.StartsWith("/run/", StringComparison.Ordinal) && !root.StartsWith("/run/media/", StringComparison.Ordinal) ||
               root.StartsWith("/boot", StringComparison.Ordinal) || root.StartsWith("/snap", StringComparison.Ordinal) ||
               root.StartsWith("/var/", StringComparison.Ordinal) || root.StartsWith("/System/Volumes", StringComparison.Ordinal) ||
               root.StartsWith("/private/", StringComparison.Ordinal);
    }

    private static bool IsRemovableMountPoint(string root) =>
        root.StartsWith("/media/", StringComparison.Ordinal) || root.StartsWith("/run/media/", StringComparison.Ordinal) ||
        root.StartsWith("/Volumes/", StringComparison.Ordinal) || root.StartsWith("/mnt/", StringComparison.Ordinal);
}
