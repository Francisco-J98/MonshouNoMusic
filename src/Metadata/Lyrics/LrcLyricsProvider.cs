using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Utils.Hashing;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Metadata.Lyrics;

/// <summary>
/// Letras sincronizadas. Orden de búsqueda al cargar: ruta guardada en la BD → <c>.lrc</c> hermano
/// del audio (mismo nombre, cualquier capitalización de extensión) → copia privada de la app →
/// letra embebida en los tags (si contiene marcas de tiempo se trata como LRC).
/// Al guardar se escribe de forma atómica junto al audio cuando la plataforma lo permite; si no
/// (Android 10+ sin propiedad del directorio) se guarda en el directorio privado de la app, que
/// también se consulta al cargar, de modo que el usuario nunca pierde la edición.
/// </summary>
public sealed class LrcLyricsProvider : ILyricsProvider
{
    private readonly string _privateDirectory;
    private readonly IPlatformFileGateway _gateway;
    private readonly ILibraryRepository _library;
    private readonly AppEventHub _events;

    public LrcLyricsProvider(string dataDirectory, IPlatformFileGateway gateway, ILibraryRepository library, AppEventHub events)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _privateDirectory = Path.Join(dataDirectory, "lyrics");
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public ValueTask<Result<LyricsDocument>> LoadAsync(Track track, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        return new ValueTask<Result<LyricsDocument>>(Task.Run(() => Load(track), cancellationToken));
    }

    public Task<Result<string>> SaveAsync(Track track, LyricsDocument lyrics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(lyrics);
        return Task.Run(() => SaveCoreAsync(track, lyrics, cancellationToken), cancellationToken);
    }

    public LyricsDocument Parse(string text) => LrcFormat.Parse(text);

    public string Serialize(LyricsDocument lyrics) => LrcFormat.Serialize(lyrics);

    public Task<Result> DeleteAsync(Track track, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(track);
        return Task.Run(() => DeleteCoreAsync(track, cancellationToken), cancellationToken);
    }

    private Result<LyricsDocument> Load(Track track)
    {
        foreach (string? candidate in Candidates(track))
        {
            if (string.IsNullOrEmpty(candidate) || !File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var info = new FileInfo(candidate);
                if (info.Length is 0 or > LrcFormat.MaxFileBytes)
                {
                    continue;
                }

                LyricsDocument doc = LrcFormat.Parse(LrcFormat.Decode(File.ReadAllBytes(candidate)));
                if (!doc.IsEmpty)
                {
                    return Result<LyricsDocument>.Ok(doc with { Source = LyricsSource.LrcFile, FilePath = candidate });
                }
            }
            catch (Exception ex) when (AtomicFile.IsIoException(ex))
            {
                // Ilegible: se prueba el siguiente candidato.
            }
        }

        if (!string.IsNullOrWhiteSpace(track.Metadata.Lyrics))
        {
            LyricsDocument embedded = LrcFormat.Parse(track.Metadata.Lyrics);
            return Result<LyricsDocument>.Ok(embedded with { Source = LyricsSource.Embedded });
        }

        return Result<LyricsDocument>.Fail(ErrorCode.FileNotFound, "no lyrics");
    }

    private async Task<Result<string>> SaveCoreAsync(Track track, LyricsDocument lyrics, CancellationToken ct)
    {
        if (lyrics.IsEmpty)
        {
            Result deleted = await DeleteCoreAsync(track, ct).ConfigureAwait(false);
            return deleted.IsSuccess ? Result<string>.Ok(string.Empty) : Result<string>.Fail(deleted.Error, deleted.Detail);
        }

        byte[] bytes = Encoding.UTF8.GetBytes(LrcFormat.Serialize(lyrics));
        if (bytes.Length > LrcFormat.MaxFileBytes)
        {
            return Result<string>.Fail(ErrorCode.InvalidArgument, "lyrics too large");
        }

        string sibling = SiblingPath(track.Location.FilePath);
        string target = sibling;
        Result written = Result.Fail(ErrorCode.AccessDenied);
        if (_gateway.CanReplaceInPlace(track.Location))
        {
            written = AtomicFile.WriteAllBytes(sibling, bytes);
        }

        if (written.IsFailure)
        {
            Directory.CreateDirectory(_privateDirectory);
            target = PrivatePath(track.Location.FilePath);
            written = AtomicFile.WriteAllBytes(target, bytes);
            if (written.IsFailure)
            {
                return Result<string>.Fail(written.Error, written.Detail);
            }
        }
        else
        {
            // Si había una copia privada antigua, la hermana pasa a ser la fuente de verdad.
            AtomicFile.DeleteQuietly(PrivatePath(track.Location.FilePath));
        }

        await PersistPathAsync(track, target, ct).ConfigureAwait(false);
        return Result<string>.Ok(target);
    }

    private async Task<Result> DeleteCoreAsync(Track track, CancellationToken ct)
    {
        string privatePath = PrivatePath(track.Location.FilePath);
        AtomicFile.DeleteQuietly(privatePath);
        string? stored = track.LyricsFilePath;
        Result result = Result.Ok;
        if (!string.IsNullOrEmpty(stored) && File.Exists(stored) && !stored.Equals(privatePath, StringComparison.Ordinal))
        {
            try
            {
                File.Delete(stored);
                _gateway.NotifyMediaChanged(stored, null);
            }
            catch (Exception ex) when (AtomicFile.IsIoException(ex))
            {
                result = Result.Fail(AtomicFile.MapException(ex), ex.Message);
            }
        }

        if (result.IsSuccess)
        {
            await PersistPathAsync(track, null, ct).ConfigureAwait(false);
        }

        return result;
    }

    private async Task PersistPathAsync(Track track, string? path, CancellationToken ct)
    {
        if (track.Id.IsValid)
        {
            await _library.UpsertTracksAsync([track with { LyricsFilePath = path }], ct).ConfigureAwait(false);
        }

        _events.DeferredLyricsChanged.Enqueue(new LyricsChangedEvent(track.Id));
    }

    private string?[] Candidates(Track track)
    {
        string path = track.Location.FilePath;
        string? directory = Path.GetDirectoryName(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        return
        [
            track.LyricsFilePath,
            directory is null ? null : Path.Join(directory, stem + ".lrc"),
            directory is null ? null : Path.Join(directory, stem + ".LRC"),
            directory is null ? null : Path.Join(directory, stem + ".Lrc"),
            PrivatePath(path),
        ];
    }

    private static string SiblingPath(string audioPath) => Path.ChangeExtension(audioPath, ".lrc");

    private string PrivatePath(string audioPath) =>
        Path.Join(_privateDirectory, Fnv1a64.HashPathIgnoreCase(audioPath).ToString("x16", CultureInfo.InvariantCulture) + ".lrc");
}
