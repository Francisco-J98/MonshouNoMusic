using MonshouNoMusic.Core.Events;

namespace MonshouNoMusic.Core.Services;

/// <summary>
/// Canales de eventos de la aplicación, preasignados al arranque. Los canales "Deferred" aceptan
/// publicaciones desde hilos de fondo y se drenan en el hilo principal mediante
/// <see cref="DispatchDeferred"/> (llamado una vez por frame).
/// </summary>
public sealed class AppEventHub
{
    public AppEventHub()
    {
        DeferredScanProgress = new DeferredEventChannel<LibraryScanProgressEvent>(ScanProgress, capacity: 64, overwriteOldest: true);
        DeferredLibraryChanged = new DeferredEventChannel<LibraryChangedEvent>(LibraryChanged, capacity: 512, overwriteOldest: false);
        DeferredMediaCommands = new DeferredEventChannel<MediaCommandEvent>(MediaCommands, capacity: 64, overwriteOldest: false);
        DeferredAudioFocus = new DeferredEventChannel<AudioFocusChangedEvent>(AudioFocus, capacity: 16, overwriteOldest: true);
        DeferredFileOperations = new DeferredEventChannel<FileOperationCompletedEvent>(FileOperations, capacity: 128, overwriteOldest: false);
        DeferredTrackChanged = new DeferredEventChannel<TrackChangedEvent>(TrackChanged, capacity: 16, overwriteOldest: true);
        DeferredQueueChanged = new DeferredEventChannel<QueueChangedEvent>(QueueChanged, capacity: 16, overwriteOldest: true);
        DeferredPermission = new DeferredEventChannel<PermissionChangedEvent>(PermissionChanged, capacity: 8, overwriteOldest: true);
        DeferredPlaybackState = new DeferredEventChannel<PlaybackStateChangedEvent>(PlaybackState, capacity: 32, overwriteOldest: true);
        DeferredArtworkLoaded = new DeferredEventChannel<ArtworkLoadedEvent>(ArtworkLoaded, capacity: 256, overwriteOldest: false);
        DeferredPlaylistChanged = new DeferredEventChannel<PlaylistChangedEvent>(PlaylistChanged, capacity: 128, overwriteOldest: false);
        DeferredLyricsChanged = new DeferredEventChannel<LyricsChangedEvent>(LyricsChanged, capacity: 32, overwriteOldest: true);
    }

    public EventChannel<TrackChangedEvent> TrackChanged { get; } = new();
    public EventChannel<PlaybackStateChangedEvent> PlaybackState { get; } = new();
    public EventChannel<MediaCommandEvent> MediaCommands { get; } = new();
    public EventChannel<AudioFocusChangedEvent> AudioFocus { get; } = new();
    public EventChannel<QueueChangedEvent> QueueChanged { get; } = new();
    public EventChannel<LibraryScanProgressEvent> ScanProgress { get; } = new();
    public EventChannel<LibraryChangedEvent> LibraryChanged { get; } = new();
    public EventChannel<FileOperationCompletedEvent> FileOperations { get; } = new();
    public EventChannel<ThemeChangedEvent> ThemeChanged { get; } = new();
    public EventChannel<LayoutChangedEvent> LayoutChanged { get; } = new();
    public EventChannel<PermissionChangedEvent> PermissionChanged { get; } = new();
    public EventChannel<ArtworkLoadedEvent> ArtworkLoaded { get; } = new();
    public EventChannel<PlaylistChangedEvent> PlaylistChanged { get; } = new();
    public EventChannel<LyricsChangedEvent> LyricsChanged { get; } = new();

    public DeferredEventChannel<LibraryScanProgressEvent> DeferredScanProgress { get; }
    public DeferredEventChannel<LibraryChangedEvent> DeferredLibraryChanged { get; }
    public DeferredEventChannel<MediaCommandEvent> DeferredMediaCommands { get; }
    public DeferredEventChannel<AudioFocusChangedEvent> DeferredAudioFocus { get; }
    public DeferredEventChannel<FileOperationCompletedEvent> DeferredFileOperations { get; }
    public DeferredEventChannel<PlaybackStateChangedEvent> DeferredPlaybackState { get; }
    public DeferredEventChannel<TrackChangedEvent> DeferredTrackChanged { get; }
    public DeferredEventChannel<QueueChangedEvent> DeferredQueueChanged { get; }
    public DeferredEventChannel<PermissionChangedEvent> DeferredPermission { get; }
    public DeferredEventChannel<ArtworkLoadedEvent> DeferredArtworkLoaded { get; }
    public DeferredEventChannel<PlaylistChangedEvent> DeferredPlaylistChanged { get; }
    public DeferredEventChannel<LyricsChangedEvent> DeferredLyricsChanged { get; }

    /// <summary>Despacha todos los canales diferidos. Hilo principal, una vez por frame. Zero-GC.</summary>
    public int DispatchDeferred()
    {
        int total = DeferredMediaCommands.Dispatch();
        total += DeferredAudioFocus.Dispatch();
        total += DeferredPlaybackState.Dispatch();
        total += DeferredTrackChanged.Dispatch();
        total += DeferredQueueChanged.Dispatch();
        total += DeferredPermission.Dispatch();
        total += DeferredFileOperations.Dispatch();
        total += DeferredLibraryChanged.Dispatch();
        total += DeferredScanProgress.Dispatch();
        total += DeferredPlaylistChanged.Dispatch();
        total += DeferredLyricsChanged.Dispatch();
        total += DeferredArtworkLoaded.Dispatch();
        return total;
    }
}
