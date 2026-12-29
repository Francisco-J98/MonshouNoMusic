using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Storage.Playlists;

/// <summary>
/// Importación/exportación M3U8 (Extended M3U, UTF-8).
/// <para><b>Importar:</b> acepta BOM, finales CRLF/LF, <c>#EXTINF</c>, <c>#PLAYLIST</c>, rutas absolutas,
/// relativas al fichero, con separadores Windows o POSIX y URIs <c>file://</c> (con escapes %XX).
/// Cada entrada se resuelve contra la biblioteca: ruta exacta → ruta sin distinguir mayúsculas →
/// nombre de fichero único (playlists creadas en otro equipo o con otra letra de unidad). Las URLs
/// remotas (<c>http://</c>…) se ignoran: el reproductor es 100 % offline.</para>
/// <para><b>Exportar:</b> escritura atómica, <c>#EXTINF:segundos,Artista - Título</c> y rutas relativas a
/// la carpeta de la playlist cuando ambas están en el mismo volumen.</para>
/// </summary>
public sealed class M3u8PlaylistInterop : IPlaylistInterop
{
    public const long MaxPlaylistFileBytes = 16L << 20;

    /// <summary>Entradas máximas: cada una puede recorrer la biblioteca entera.</summary>
    public const int MaxEntries = 50_000;

    private const int PageSize = 512;

    private readonly ILibraryRepository _library;
    private readonly IPlaylistRepository _playlists;

    public M3u8PlaylistInterop(ILibraryRepository library, IPlaylistRepository playlists)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
    }

    public async Task<Result<PlaylistImportResult>> ImportM3u8Async(string filePath, string? name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string text;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return Result<PlaylistImportResult>.Fail(ErrorCode.FileNotFound, filePath);
            }

            if (info.Length > MaxPlaylistFileBytes)
            {
                return Result<PlaylistImportResult>.Fail(ErrorCode.InvalidArgument, "playlist file too large");
            }

            byte[] bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
            text = Decode(bytes);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<PlaylistImportResult>.Fail(AtomicFile.MapException(ex), ex.Message);
        }

        List<M3uEntry> entries = Parse(text, out string? declaredName);
        if (entries.Count > MaxEntries)
        {
            return Result<PlaylistImportResult>.Fail(ErrorCode.InvalidArgument, "too many playlist entries");
        }

        string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? string.Empty;
        var resolved = new List<TrackId>(entries.Count);
        var missing = new List<string>();
        foreach (M3uEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TrackId id = await ResolveAsync(entry, baseDirectory, cancellationToken).ConfigureAwait(false);
            if (id.IsValid)
            {
                resolved.Add(id);
            }
            else
            {
                missing.Add(entry.Location);
            }
        }

        string playlistName = !string.IsNullOrWhiteSpace(name) ? name
            : !string.IsNullOrWhiteSpace(declaredName) ? declaredName
            : Path.GetFileNameWithoutExtension(filePath);
        Result<Playlist> created = await _playlists.CreateAsync(playlistName, PlaylistKind.Manual, null, cancellationToken).ConfigureAwait(false);
        if (created.IsFailure)
        {
            return Result<PlaylistImportResult>.Fail(created.Error, created.Detail);
        }

        Result filled = await _playlists.ReplaceTracksAsync(created.Value!.Id, resolved.ToArray(), cancellationToken).ConfigureAwait(false);
        if (filled.IsFailure)
        {
            await _playlists.DeleteAsync(created.Value.Id, CancellationToken.None).ConfigureAwait(false);
            return Result<PlaylistImportResult>.Fail(filled.Error, filled.Detail);
        }

        Playlist final = await _playlists.GetAsync(created.Value.Id, cancellationToken).ConfigureAwait(false) ?? created.Value;
        return Result<PlaylistImportResult>.Ok(new PlaylistImportResult(final, entries.Count, resolved.Count, missing));
    }

    public async Task<Result<int>> ExportM3u8Async(PlaylistId id, string destinationPath, bool relativePaths, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        Playlist? playlist = await _playlists.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (playlist is null)
        {
            return Result<int>.Fail(ErrorCode.FileNotFound, "playlist");
        }

        string fullDestination = Path.GetFullPath(destinationPath);
        string baseDirectory = Path.GetDirectoryName(fullDestination) ?? string.Empty;
        var sb = new StringBuilder(64 * 1024);
        sb.Append("#EXTM3U\n");
        sb.Append("#PLAYLIST:").Append(OneLine(playlist.Name)).Append('\n');

        var ids = new TrackId[PageSize];
        var tracks = new Track?[PageSize];
        int offset = 0;
        int written = 0;
        while (true)
        {
            int n = await _playlists.GetTrackIdsAsync(id, offset, ids, cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                break;
            }

            Array.Clear(tracks);
            await _library.GetTracksAsync(ids.AsMemory(0, n), tracks.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
            for (int i = 0; i < n; i++)
            {
                if (tracks[i] is not { } t)
                {
                    continue;
                }

                long seconds = t.Audio.Duration > TimeSpan.Zero ? (long)Math.Round(t.Audio.Duration.TotalSeconds) : -1;
                string label = t.Metadata.Artist.Length > 0 ? t.Metadata.Artist + " - " + t.DisplayTitle : t.DisplayTitle;
                sb.Append("#EXTINF:").Append(seconds.ToString(CultureInfo.InvariantCulture)).Append(',').Append(OneLine(label)).Append('\n');
                sb.Append(FormatPath(t.Location.FilePath, baseDirectory, relativePaths)).Append('\n');
                written++;
            }

            offset += n;
            if (n < ids.Length)
            {
                break;
            }
        }

        try
        {
            string? directory = Path.GetDirectoryName(fullDestination);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<int>.Fail(AtomicFile.MapException(ex), ex.Message);
        }

        Result saved = AtomicFile.WriteAllBytes(fullDestination, Encoding.UTF8.GetBytes(sb.ToString()));
        return saved.IsSuccess ? Result<int>.Ok(written) : Result<int>.Fail(saved.Error, saved.Detail);
    }

    // ------------------------------------------------------------------ Parsing

    /// <summary>Entrada de una playlist: ubicación tal cual aparece y duración de <c>#EXTINF</c> (-1 si no hay).</summary>
    public readonly record struct M3uEntry(string Location, int DurationSeconds, string Title);

    public static List<M3uEntry> Parse(string text, out string? playlistName)
    {
        ArgumentNullException.ThrowIfNull(text);
        playlistName = null;
        var entries = new List<M3uEntry>();
        int pendingDuration = -1;
        string pendingTitle = string.Empty;
        foreach (ReadOnlySpan<char> raw in text.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> line = raw.Trim();
            if (line.IsEmpty)
            {
                continue;
            }

            if (line[0] == '#')
            {
                if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                {
                    ReadOnlySpan<char> info = line[8..];
                    int comma = info.IndexOf(',');
                    ReadOnlySpan<char> durationPart = comma >= 0 ? info[..comma] : info;
                    int space = durationPart.IndexOf(' ');
                    if (space >= 0)
                    {
                        durationPart = durationPart[..space]; // atributos tvg-* tras la duración
                    }

                    pendingDuration = double.TryParse(durationPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d >= 0
                        ? (int)Math.Min(d, int.MaxValue)
                        : -1;
                    pendingTitle = comma >= 0 ? info[(comma + 1)..].Trim().ToString() : string.Empty;
                }
                else if (line.StartsWith("#PLAYLIST:", StringComparison.OrdinalIgnoreCase))
                {
                    playlistName = TextSanitizer.Clean(line[10..].ToString(), SqlitePlaylistRepository.MaxNameLength, multiline: false);
                }

                continue;
            }

            if (entries.Count > MaxEntries)
            {
                break; // ya supera el máximo: ImportM3u8Async la rechaza
            }

            entries.Add(new M3uEntry(line.ToString(), pendingDuration, pendingTitle));
            pendingDuration = -1;
            pendingTitle = string.Empty;
        }

        return entries;
    }

    /// <summary>Convierte la ubicación de una entrada en ruta absoluta local, o null si no es local.</summary>
    public static string? ToLocalPath(string location, string baseDirectory)
    {
        string s = location.Trim();
        if (s.Length == 0)
        {
            return null;
        }

        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out Uri? uri) || !uri.IsFile)
            {
                return null;
            }

            s = uri.LocalPath;
        }
        else if (s.Contains("://", StringComparison.Ordinal))
        {
            return null; // http(s), rtsp…: no soportado offline
        }

        bool windowsStyle = s.Length >= 2 && s[1] == ':' && char.IsAsciiLetter(s[0]);
        if (Path.DirectorySeparatorChar == '/')
        {
            s = s.Replace('\\', '/');
        }
        else
        {
            s = s.Replace('/', '\\');
        }

        try
        {
            if (windowsStyle && Path.DirectorySeparatorChar == '/')
            {
                return s; // ruta de Windows en Linux/Android: solo servirá la coincidencia por nombre
            }

            return Path.IsPathRooted(s) ? Path.GetFullPath(s) : Path.GetFullPath(Path.Join(baseDirectory, s));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private async Task<TrackId> ResolveAsync(M3uEntry entry, string baseDirectory, CancellationToken ct)
    {
        string? path = ToLocalPath(entry.Location, baseDirectory);
        if (path is null)
        {
            return TrackId.None;
        }

        Track? exact = await _library.FindByPathAsync(path, ct).ConfigureAwait(false);
        if (exact is not null)
        {
            return exact.Id;
        }

        string fileName = Path.GetFileName(path.Replace('\\', '/'));
        if (fileName.Length == 0)
        {
            return TrackId.None;
        }

        IReadOnlyList<Track> candidates = await _library.FindByFileNameAsync(fileName, 16, ct).ConfigureAwait(false);
        Track? best = null;
        foreach (Track c in candidates)
        {
            if (string.Equals(c.Location.FilePath, path, StringComparison.OrdinalIgnoreCase))
            {
                return c.Id;
            }

            // Desempate por duración de #EXTINF (±2 s) cuando hay varios ficheros con el mismo nombre.
            if (entry.DurationSeconds >= 0 && Math.Abs(c.Audio.Duration.TotalSeconds - entry.DurationSeconds) <= 2)
            {
                best ??= c;
            }
        }

        if (best is not null)
        {
            return best.Id;
        }

        return candidates.Count == 1 ? candidates[0].Id : TrackId.None;
    }

    private static string Decode(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(span[3..]);
        }

        if (span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(span[2..]);
        }

        // .m3u clásico puede ser Latin-1/ANSI.
        return System.Text.Unicode.Utf8.IsValid(span) ? Encoding.UTF8.GetString(span) : Encoding.Latin1.GetString(span);
    }

    private static string FormatPath(string path, string baseDirectory, bool relative)
    {
        if (relative && baseDirectory.Length > 0)
        {
            string? pathRoot = Path.GetPathRoot(path);
            string? baseRoot = Path.GetPathRoot(baseDirectory);
            if (string.Equals(pathRoot, baseRoot, PathUtils.PathComparison))
            {
                string rel = Path.GetRelativePath(baseDirectory, path);
                if (!Path.IsPathRooted(rel))
                {
                    return rel;
                }
            }
        }

        return path;
    }

    private static string OneLine(string value) => value.Replace('\r', ' ').Replace('\n', ' ');
}
