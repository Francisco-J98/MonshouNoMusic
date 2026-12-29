using System;
using Godot;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Layout;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.UI.Shell;

/// <summary>
/// Contexto de la capa UI: referencias resueltas UNA vez desde el <see cref="ServiceRegistry"/>
/// (las vistas y filas no buscan servicios en caliente). Lo crea <see cref="MainShell"/>; todas las
/// propiedades opcionales pueden ser <c>null</c> si un servicio no se registró (p. ej. pruebas aisladas).
/// Solo hilo principal.
/// </summary>
public sealed class UiContext
{
    public UiContext(ServiceRegistry services, AppEventHub events, ThemeService theme)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        Events = events ?? throw new ArgumentNullException(nameof(events));
        Theme = theme ?? throw new ArgumentNullException(nameof(theme));
        services.TryGet(out IPlatformServices? platform);
        Platform = platform;
        services.TryGet(out IPlaybackController? controller);
        Playback = controller;
        services.TryGet(out IAudioEngine? engine);
        Engine = engine;
        services.TryGet(out IEqualizer? eq);
        Equalizer = eq;
        services.TryGet(out ISpectrumProvider? spectrum);
        Spectrum = spectrum;
        services.TryGet(out ILibraryRepository? library);
        Library = library;
        services.TryGet(out ILibraryScanner? scanner);
        Scanner = scanner;
        services.TryGet(out ISettingsStore? settings);
        Settings = settings;
        services.TryGet(out IArtworkCache<ImageTexture>? artwork);
        Artwork = artwork;
        services.TryGet(out IArtworkEditorFactory<ImageTexture>? artworkEditors);
        ArtworkEditors = artworkEditors;
        services.TryGet(out IMetadataReader? reader);
        MetadataReader = reader;
        services.TryGet(out IAppStatus? status);
        Status = status;
        services.TryGet(out IMetadataEditor? editor);
        MetadataEditor = editor;
        services.TryGet(out ILyricsProvider? lyrics);
        Lyrics = lyrics;
        services.TryGet(out IPlaylistRepository? playlists);
        Playlists = playlists;
        services.TryGet(out IPlaylistInterop? interop);
        PlaylistInterop = interop;
        services.TryGet(out IFileOperationService? files);
        Files = files;
        services.TryGet(out IStorageVolumeProvider? volumes);
        Volumes = volumes;
        services.TryGet(out IStoragePermissionService? permissions);
        Permissions = permissions;
    }

    /// <summary>Contexto activo (asignado por el shell en <c>_Ready</c>).</summary>
    public static UiContext? Current { get; set; }

    public ServiceRegistry Services { get; }

    public AppEventHub Events { get; }

    public ThemeService Theme { get; }

    public IPlatformServices? Platform { get; }

    public IPlaybackController? Playback { get; }

    public IAudioEngine? Engine { get; }

    public IEqualizer? Equalizer { get; }

    public ISpectrumProvider? Spectrum { get; }

    public ILibraryRepository? Library { get; }

    public ILibraryScanner? Scanner { get; }

    public ISettingsStore? Settings { get; }

    public IArtworkCache<ImageTexture>? Artwork { get; }

    public IArtworkEditorFactory<ImageTexture>? ArtworkEditors { get; }

    public IMetadataReader? MetadataReader { get; }

    /// <summary>Estado del arranque y datos para «Copiar diagnóstico».</summary>
    public IAppStatus? Status { get; }

    public IMetadataEditor? MetadataEditor { get; }

    public ILyricsProvider? Lyrics { get; }

    public IPlaylistRepository? Playlists { get; }

    public IPlaylistInterop? PlaylistInterop { get; }

    public IFileOperationService? Files { get; }

    public IStorageVolumeProvider? Volumes { get; }

    public IStoragePermissionService? Permissions { get; }

    public bool IsMobile => Platform?.IsMobile ?? OS.HasFeature("mobile");

    /// <summary>Cadenas "m:ss" cacheadas (barra de progreso y filas sin basura).</summary>
    public DurationLabelCache Durations { get; } = new();

    /// <summary>Modelo observable de la pista en curso (lo actualiza el shell).</summary>
    public NowPlayingModel NowPlaying { get; } = new();

    public SettingsCoordinator? SettingsCoordinator { get; set; }

    public NavigationController? Navigation { get; set; }

    public OrientationController? Orientation { get; set; }

    public DialogHost? Dialogs { get; set; }

    public ToastHost? Toasts { get; set; }

    /// <summary>Muestra un aviso breve si hay host de toasts.</summary>
    public void Toast(string message)
    {
        // También al registro: «Copiar diagnóstico» incluye las últimas líneas, así se ve qué avisó la app.
        MonshouNoMusic.Core.Logging.Logger.Info(MonshouNoMusic.Core.Logging.LogCategory.UI, "Aviso: " + message);
        Toasts?.Show(message);
    }
}
