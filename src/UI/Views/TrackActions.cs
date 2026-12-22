using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.UI.Shell;

namespace MonshouNoMusic.UI.Views;

/// <summary>Contexto opcional del menú de pista (playlist de origen para "Quitar de la playlist").</summary>
public readonly record struct TrackMenuContext(PlaylistId Playlist, int PlaylistPosition)
{
    public static TrackMenuContext None => new(PlaylistId.None, -1);
}

/// <summary>
/// Acciones sobre una pista desde menús contextuales (pulsación larga, clic derecho o botón ⋮):
/// cola, playlists, navegación a álbum/artista, favorito, edición de etiquetas, renombrar, mover y
/// eliminar (con confirmación y consentimiento de Android gestionado por la capa Storage/Platform).
/// </summary>
public static class TrackActions
{
    public static void ShowMenu(Track track, TrackMenuContext context = default)
    {
        UiContext? ui = UiContext.Current;
        if (ui?.Dialogs is null)
        {
            return;
        }

        var labels = new List<string>(12);
        var actions = new List<Action>(12);
        void Add(string label, Action action)
        {
            labels.Add(label);
            actions.Add(action);
        }

        Add("Reproducir a continuación", () => PlayNext(ui, track));
        Add("Añadir a la cola", () => Enqueue(ui, track));
        Add("Añadir a playlist…", () => AddToPlaylist(ui, track));
        if (track.Metadata.Album.Length > 0)
        {
            Add("Ir al álbum", () => OpenGroup(ui, new LibraryGroup(LibraryGroupKind.Album, track.Metadata.Album, track.Metadata.EffectiveAlbumArtist, 0, TimeSpan.Zero, track.Artwork, track.Id)));
        }

        if (track.Metadata.Artist.Length > 0)
        {
            Add("Ir al artista", () => OpenGroup(ui, new LibraryGroup(LibraryGroupKind.Artist, track.Metadata.Artist, string.Empty, 0, TimeSpan.Zero, track.Artwork, track.Id)));
        }

        Add(track.Stats.IsFavorite ? "Quitar de favoritos" : "Añadir a favoritos", () => _ = ToggleFavoriteAsync(ui, track));
        Add("Editar etiquetas y carátula", () => ui.Navigation?.Push(new MetadataEditorView(track)));
        if (context.Playlist.IsValid && context.PlaylistPosition >= 0)
        {
            Add("Quitar de la playlist", () => _ = RemoveFromPlaylistAsync(ui, context));
        }

        Add("Renombrar archivo…", () => Rename(ui, track));
        Add("Mover a carpeta…", () => Move(ui, track));
        int deleteIndex = labels.Count;
        Add("Eliminar archivo", () => Delete(ui, track));

        ui.Dialogs.Choose(track.DisplayTitle, labels.ToArray(), index =>
        {
            if ((uint)index < (uint)actions.Count)
            {
                actions[index]();
            }
        }, deleteIndex);
    }

    public static void PlayNext(UiContext ui, Track track)
    {
        if (ui.Playback is null)
        {
            return;
        }

        ReadOnlySpan<TrackId> one = [track.Id];
        if (ui.Playback.Queue.Count == 0)
        {
            ui.Playback.PlayQueue(one, 0);
            return;
        }

        ui.Playback.Queue.EnqueueNext(one);
        PublishQueue(ui);
        ui.Toast("Sonará a continuación");
    }

    public static void Enqueue(UiContext ui, Track track)
    {
        if (ui.Playback is null)
        {
            return;
        }

        ReadOnlySpan<TrackId> one = [track.Id];
        if (ui.Playback.Queue.Count == 0)
        {
            ui.Playback.PlayQueue(one, 0);
            return;
        }

        ui.Playback.Queue.Enqueue(one);
        PublishQueue(ui);
        ui.Toast("Añadida a la cola");
    }

    public static void PublishQueue(UiContext ui)
    {
        if (ui.Playback is { } p)
        {
            ui.Events.QueueChanged.Publish(new QueueChangedEvent(p.Queue.Count, p.Queue.CurrentIndex));
        }
    }

    public static void OpenGroup(UiContext ui, LibraryGroup group) => ui.Navigation?.Push(new TrackListPage(group));

    public static void AddToPlaylist(UiContext ui, Track track) => _ = AddToPlaylistAsync(ui, [track.Id]);

    /// <summary>Elige una playlist manual (o crea una) y añade las pistas.</summary>
    public static async Task AddToPlaylistAsync(UiContext ui, TrackId[] ids)
    {
        IPlaylistRepository? repo = ui.Playlists;
        if (repo is null || ui.Dialogs is null)
        {
            return;
        }

        IReadOnlyList<Playlist> all = await Task.Run(async () => await repo.GetAllAsync(default).ConfigureAwait(false)).ConfigureAwait(true);
        var manual = new List<Playlist>(all.Count);
        foreach (Playlist p in all)
        {
            if (p.Kind == PlaylistKind.Manual)
            {
                manual.Add(p);
            }
        }

        var names = new string[manual.Count + 1];
        names[0] = "＋ Nueva playlist…";
        for (int i = 0; i < manual.Count; i++)
        {
            names[i + 1] = manual[i].Name;
        }

        ui.Dialogs.Choose("Añadir a playlist", names, index =>
        {
            if (index == 0)
            {
                ui.Dialogs.Prompt("Nueva playlist", null, string.Empty, "Nombre", "Crear", name =>
                {
                    if (name is not null)
                    {
                        _ = CreateAndAddAsync(ui, repo, name, ids);
                    }
                });
            }
            else if (index > 0)
            {
                _ = AddAsync(ui, repo, manual[index - 1], ids);
            }
        });
    }

    private static async Task CreateAndAddAsync(UiContext ui, IPlaylistRepository repo, string name, TrackId[] ids)
    {
        Result<Playlist> created = await Task.Run(async () => await repo.CreateAsync(name, PlaylistKind.Manual, null, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (created.IsSuccess)
        {
            await AddAsync(ui, repo, created.Value!, ids).ConfigureAwait(true);
        }
        else
        {
            ui.Toast(UserMessages.For(created.Error));
        }
    }

    private static async Task AddAsync(UiContext ui, IPlaylistRepository repo, Playlist playlist, TrackId[] ids)
    {
        Result r = await Task.Run(async () => await repo.AddTracksAsync(playlist.Id, ids, -1, default).ConfigureAwait(false)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? string.Concat("Añadida a «", playlist.Name, "»") : UserMessages.For(r.Error));
    }

    private static async Task RemoveFromPlaylistAsync(UiContext ui, TrackMenuContext context)
    {
        if (ui.Playlists is not { } repo)
        {
            return;
        }

        int[] positions = [context.PlaylistPosition];
        Result r = await Task.Run(async () => await repo.RemoveTracksAtAsync(context.Playlist, positions, default).ConfigureAwait(false)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? "Quitada de la playlist" : UserMessages.For(r.Error));
    }

    public static async Task ToggleFavoriteAsync(UiContext ui, Track track)
    {
        if (ui.Library is null)
        {
            return;
        }

        // Se lee el estado real de la base de datos: la copia de la pista que tiene la vista puede ser antigua
        // (dos toques seguidos, o reproducciones contadas después de cargarla) y antes se guardaba encima.
        ILibraryRepository library = ui.Library;
        TrackId id = track.Id;
        (Result Result, bool Favorite) outcome = await Task.Run(async () =>
        {
            Track? fresh = await library.GetTrackAsync(id, default).ConfigureAwait(false);
            bool target = !(fresh ?? track).Stats.IsFavorite;
            Result written = await library.SetFavoriteAsync(id, target, default).ConfigureAwait(false);
            return (written, target);
        }).ConfigureAwait(true);
        if (outcome.Result.IsSuccess)
        {
            ui.Events.LibraryChanged.Publish(new LibraryChangedEvent(track.Id, LibraryChangeKind.Updated));
            ui.Toast(outcome.Favorite ? "Añadida a favoritos" : "Quitada de favoritos");
        }
        else
        {
            ui.Toast(UserMessages.For(outcome.Result.Error));
        }
    }

    private static void Rename(UiContext ui, Track track)
    {
        if (ui.Files is null || ui.Dialogs is null)
        {
            return;
        }

        string current = new(track.Location.FileNameWithoutExtension);
        ui.Dialogs.Prompt("Renombrar archivo", "Se conserva la extensión del archivo.", current, "Nuevo nombre", "Renombrar", name =>
        {
            if (name is not null && name != current)
            {
                _ = RunFileOpAsync(ui, () => ui.Files.RenameAsync(track, name, default), "Archivo renombrado");
            }
        });
    }

    private static void Move(UiContext ui, Track track)
    {
        if (ui.Files is null || ui.Dialogs is null)
        {
            return;
        }

        string start = System.IO.Path.GetDirectoryName(track.Location.FilePath) ?? string.Empty;
        Node? owner = ui.Dialogs;
        FilePicker.PickDirectory(owner, "Mover a…", start, dir =>
            _ = RunFileOpAsync(ui, () => ui.Files.MoveAsync(track, dir, default), "Archivo movido"));
    }

    public static void Delete(UiContext ui, Track track)
    {
        if (ui.Files is null || ui.Dialogs is null)
        {
            return;
        }

        void Run() => _ = RunFileOpAsync(ui, () => ui.Files.DeleteAsync(track, default), "Archivo eliminado");
        if (ui.SettingsCoordinator?.Current.ConfirmBeforeDelete == false)
        {
            Run();
            return;
        }

        ui.Dialogs.Confirm(
            "¿Eliminar archivo?",
            string.Concat("«", track.DisplayTitle, "» se borrará del almacenamiento y de la biblioteca. Esta acción no se puede deshacer."),
            "Eliminar",
            danger: true,
            ok =>
            {
                if (ok)
                {
                    Run();
                }
            });
    }

    private static async Task RunFileOpAsync(UiContext ui, Func<Task<FileOperationOutcome>> op, string success)
    {
        FileOperationOutcome outcome = await Task.Run(op).ConfigureAwait(true);
        ui.Toast(outcome.Result.IsSuccess ? success : UserMessages.For(outcome.Result.Error));
    }
}
