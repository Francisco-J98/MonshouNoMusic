using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Artwork;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Ajustes y gestor de rutas: apariencia (modo, acento, acento por carátula), orientación (auto,
/// vertical, horizontal, coche), reproducción (gapless, crossfade, ReplayGain), carpetas vigiladas
/// (añadir/quitar/activar, volúmenes y tarjetas SD detectados, reescaneo), confirmación de borrado,
/// caché de carátulas y permisos de Android. Todo pasa por <see cref="Data.SettingsCoordinator"/>.
/// </summary>
public sealed partial class SettingsView : PageView, IEventListener<LibraryScanProgressEvent>, IEventListener<PermissionChangedEvent>
{
    private static readonly string[] ThemeLabels = ["AMOLED", "Pizarra", "Claro", "Sistema", "Estelar"];
    private static readonly string[] OrientationLabels = ["Automática", "Vertical", "Horizontal", "Coche"];

    private readonly Button[] _themeChips = new Button[ThemeLabels.Length];
    private readonly Button[] _orientationChips = new Button[4];
    private readonly HFlowContainer _swatches = new();
    private readonly ToggleSwitch _accentFromArt = new();
    private readonly ToggleSwitch _gapless = new();
    private readonly ValueSlider _crossfade = new() { MinValue = 0, MaxValue = 12, Step = 0.5 / 12, CustomMinimumSize = new Vector2(140, 48) };
    private readonly Label _crossfadeValue = new() { CustomMinimumSize = new Vector2(40, 0), ThemeTypeVariation = ThemeNames.CaptionLabel };
    private readonly OptionButton _replayGain = new() { CustomMinimumSize = new Vector2(160, 48) };
    private readonly ToggleSwitch _preventClipping = new();
    private readonly ToggleSwitch _resume = new();
    private readonly Button[] _speedChips = new Button[7];
    private readonly ToggleSwitch _preservePitch = new();
    private readonly ToggleSwitch _resumeLong = new();
    private readonly ToggleSwitch _confirmDelete = new();
    private readonly VBoxContainer _folders = new();
    private readonly Label _volumes = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _scanStatus = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _permission = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly ColorPickerButton _customAccent = new() { CustomMinimumSize = new Vector2(48, 48), TooltipText = "Color personalizado", EditAlpha = false };
    private int _settingsVersion = -1;
    private bool _refreshing;

    public override string Title => "Ajustes";

    public override bool KeepAlive => true;

    protected override void Build()
    {
        VBoxContainer content = UiFactory.VBox(6);

        // ---- Apariencia
        content.AddChild(Header("Apariencia"));
        HFlowContainer themes = UiFactory.Flow();
        for (int i = 0; i < ThemeLabels.Length; i++)
        {
            ThemeMode mode = (ThemeMode)i;
            _themeChips[i] = UiFactory.Chip(ThemeLabels[i], false, _ => Change(s => s with { Theme = mode }));
            themes.AddChild(_themeChips[i]);
        }

        content.AddChild(themes);
        _swatches.AddThemeConstantOverride(ThemeNames.HSeparation, 6);
        _swatches.AddThemeConstantOverride(ThemeNames.VSeparation, 6);
        foreach (uint accent in ThemePalettes.PresetAccents)
        {
            uint value = accent;
            var swatch = new AccentSwatch(value);
            swatch.Pressed += () => Change(s => s with { AccentRgba = value, AccentFromArtwork = false });
            _swatches.AddChild(swatch);
        }

        _customAccent.ColorChanged += c => Change(s => s with { AccentRgba = c.ToRgba32() | 0xFF, AccentFromArtwork = false });
        _swatches.AddChild(_customAccent);
        content.AddChild(UiFactory.Label("Color de acento", ThemeNames.SubtitleLabel));
        content.AddChild(_swatches);
        _accentFromArt.Toggled += on => Change(s => s with { AccentFromArtwork = on });
        content.AddChild(UiFactory.SettingRow("Acento desde la carátula", "Desactivado: se usa siempre el color elegido arriba. Activado: toma el color del álbum que suena", _accentFromArt));

        // ---- Pantalla
        content.AddChild(Header("Pantalla y rotación"));
        HFlowContainer orientation = UiFactory.Flow();
        for (int i = 0; i < OrientationLabels.Length; i++)
        {
            OrientationPreference pref = (OrientationPreference)i;
            _orientationChips[i] = UiFactory.Chip(OrientationLabels[i], false, _ => Change(s => s with { Orientation = pref }));
            orientation.AddChild(_orientationChips[i]);
        }

        content.AddChild(orientation);
        content.AddChild(UiFactory.Paragraph("Automática combina el sensor de orientación y la gravedad (con histéresis) para girar sin parpadeos. Coche fuerza horizontal con controles gigantes.", ThemeNames.CaptionLabel));

        // ---- Reproducción
        content.AddChild(Header("Reproducción"));
        _gapless.Toggled += on => ChangeAudio(a => a with { GaplessEnabled = on });
        content.AddChild(UiFactory.SettingRow("Reproducción sin pausas (gapless)", null, _gapless));
        _crossfade.ValueChanged += v => _crossfadeValue.Text = CrossfadeLabel(v);
        _crossfade.ValueCommitted += v => ChangeAudio(a => a with { CrossfadeSeconds = (float)Math.Round(v * 2) / 2f });
        content.AddChild(UiFactory.SettingRow("Fundido cruzado", "0 s = desactivado", UiFactory.HBox(4, _crossfade, _crossfadeValue)));
        foreach (string label in (ReadOnlySpan<string>)["Desactivado", "Pista", "Álbum", "Inteligente"])
        {
            _replayGain.AddItem(label);
        }

        _replayGain.ItemSelected += i => ChangeAudio(a => a with { ReplayGainMode = (ReplayGainMode)i });
        content.AddChild(UiFactory.SettingRow("ReplayGain", "Normaliza el volumen entre canciones", _replayGain));
        _preventClipping.Toggled += on => ChangeAudio(a => a with { ReplayGainPreventClipping = on });
        content.AddChild(UiFactory.SettingRow("Evitar saturación", "Limita la ganancia según el pico", _preventClipping));
        _resume.Toggled += on => Change(s => s with { ResumeLastSessionOnStart = on });
        content.AddChild(UiFactory.SettingRow("Reanudar al abrir", null, _resume));
        content.AddChild(UiFactory.Label("Velocidad de reproducción", ThemeNames.SubtitleLabel));
        HFlowContainer speeds = UiFactory.Flow();
        for (int i = 0; i < _speedChips.Length; i++)
        {
            float speed = PlaybackExtras.Speeds[i];
            _speedChips[i] = UiFactory.Chip(PlaybackExtras.SpeedLabel(speed), false, _ => ChangeAudio(a => a with { PlaybackSpeed = speed }));
            speeds.AddChild(_speedChips[i]);
        }

        content.AddChild(speeds);
        _preservePitch.Toggled += on => ChangeAudio(a => a with { PreservePitch = on });
        content.AddChild(UiFactory.SettingRow("Mantener el tono", "Al acelerar o frenar, las voces no suenan más agudas ni más graves", _preservePitch));
        _resumeLong.Toggled += on => ChangeAudio(a => a with { ResumeLongTracks = on });
        content.AddChild(UiFactory.SettingRow("Retomar pistas largas", "Las pistas de 10 minutos o más (audiolibros, sesiones) continúan donde las dejaste", _resumeLong));
        content.AddChild(UiFactory.Flow(8,
            UiFactory.Button("Ecualizador…", () => Ui?.Navigation?.ShowSection(Section.Equalizer)),
            UiFactory.Button("Temporizador de apagado…", () =>
            {
                if (Ui is { } ui)
                {
                    PlaybackExtras.ShowSleepTimer(ui);
                }
            }),
            UiFactory.Button("Estadísticas de escucha…", () => Ui?.Navigation?.Push(new StatsView()))));

        // ---- Biblioteca y carpetas
        content.AddChild(Header("Carpetas de música"));
        content.AddChild(_folders);
        content.AddChild(UiFactory.Flow(8,
            UiFactory.Button("Añadir carpeta", AddFolder, ThemeNames.AccentButton),
            UiFactory.Button("Buscar música", () => _ = DiscoverFoldersAsync()),
            UiFactory.Button("Reescanear", () => Rescan(full: false)),
            UiFactory.Button("Reescaneo completo", () => Rescan(full: true), ThemeNames.FlatButton),
            UiFactory.Button("Detener escaneo", () => Ui?.Scanner?.Cancel(), ThemeNames.FlatButton),
            UiFactory.Button("Copiar diagnóstico", () => _ = CopyDiagnosticsAsync(), ThemeNames.FlatButton)));
        content.AddChild(_scanStatus);
        content.AddChild(_volumes);

        // ---- Archivos y almacenamiento
        content.AddChild(Header("Archivos"));
        _confirmDelete.Toggled += on => Change(s => s with { ConfirmBeforeDelete = on });
        content.AddChild(UiFactory.SettingRow("Confirmar antes de eliminar", "Pide confirmación al borrar canciones del dispositivo", _confirmDelete));
        content.AddChild(UiFactory.Button("Vaciar caché de carátulas", ClearArtworkCache, ThemeNames.FlatButton));

        // ---- Permisos
        if (Ui?.IsMobile == true)
        {
            content.AddChild(Header("Permisos"));
            content.AddChild(_permission);
            content.AddChild(UiFactory.Flow(8,
                UiFactory.Button("Conceder acceso a música", RequestPermission),
                UiFactory.Button("Ajustes del sistema", () => Ui?.Platform?.OpenAppSettings(), ThemeNames.FlatButton)));
        }

        // ---- Acerca de
        content.AddChild(Header("Acerca de"));
        content.AddChild(UiFactory.Paragraph(string.Concat(
            "Monshou No Music ", ProjectSettings.GetSetting("application/config/version").AsString(),
            "\nGodot ", Engine.GetVersionInfo()["string"].AsString(), " · .NET ", System.Environment.Version.ToString(),
            " · ", RenderingServer.GetCurrentRenderingMethod()), ThemeNames.CaptionLabel));

        ScrollContainer scroll = UiFactory.Scroll(UiFactory.Margin(content, 16, 8, 16, 32));
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(scroll);

        Ui?.Events.ScanProgress.Subscribe(this);
        Ui?.Events.PermissionChanged.Subscribe(this);
    }

    protected override void OnDispose()
    {
        Ui?.Events.ScanProgress.Unsubscribe(this);
        Ui?.Events.PermissionChanged.Unsubscribe(this);
        NodeLifetime.FreeDetached(_swatches, _accentFromArt, _gapless, _crossfade, _crossfadeValue, _replayGain, _preventClipping, _resume, _preservePitch, _resumeLong, _confirmDelete, _folders, _volumes, _scanStatus, _permission, _customAccent);
    }

    protected override void OnShown()
    {
        _settingsVersion = -1;
        _ = RefreshFoldersAsync();
        RefreshVolumes();
        RefreshPermission();
        if (Ui?.Scanner is { IsScanning: true } scanner)
        {
            OnEvent(new LibraryScanProgressEvent(scanner.Progress));
        }
    }

    public override void _Process(double delta)
    {
        int version = Ui?.SettingsCoordinator?.Version ?? 0;
        if (version != _settingsVersion && IsVisibleInTree())
        {
            _settingsVersion = version;
            RefreshFromSettings();
        }
    }

    private void RefreshFromSettings()
    {
        AppSettings? s = Ui?.SettingsCoordinator?.Current;
        if (s is null)
        {
            return;
        }

        _refreshing = true;
        for (int i = 0; i < _themeChips.Length; i++)
        {
            _themeChips[i].SetPressedNoSignal(i == (int)s.Theme);
        }

        for (int i = 0; i < _orientationChips.Length; i++)
        {
            _orientationChips[i].SetPressedNoSignal(i == (int)s.Orientation);
        }

        foreach (Node child in _swatches.GetChildren())
        {
            if (child is AccentSwatch swatch)
            {
                swatch.Selected = swatch.Rgba == s.AccentRgba;
            }
        }

        _customAccent.Color = new Color(s.AccentRgba);
        _accentFromArt.On = s.AccentFromArtwork;
        _gapless.On = s.Audio.GaplessEnabled;
        _crossfade.Value = s.Audio.CrossfadeSeconds;
        _crossfadeValue.Text = CrossfadeLabel(s.Audio.CrossfadeSeconds);
        _replayGain.Select((int)s.Audio.ReplayGainMode);
        _preventClipping.On = s.Audio.ReplayGainPreventClipping;
        _resume.On = s.ResumeLastSessionOnStart;
        int speedIndex = PlaybackExtras.SpeedIndex(s.Audio.PlaybackSpeed);
        for (int i = 0; i < _speedChips.Length; i++)
        {
            _speedChips[i].SetPressedNoSignal(i == speedIndex);
        }

        _preservePitch.On = s.Audio.PreservePitch;
        _resumeLong.On = s.Audio.ResumeLongTracks;
        _confirmDelete.On = s.ConfirmBeforeDelete;
        _refreshing = false;
    }

    private void Change(Func<AppSettings, AppSettings> mutate)
    {
        if (!_refreshing)
        {
            Ui?.SettingsCoordinator?.Update(mutate);
        }
    }

    private void ChangeAudio(Func<AudioSettings, AudioSettings> mutate)
    {
        if (!_refreshing)
        {
            Ui?.SettingsCoordinator?.UpdateAudio(mutate);
        }
    }

    private static string CrossfadeLabel(double seconds) =>
        seconds < 0.25 ? "No" : string.Create(CultureInfo.InvariantCulture, $"{seconds:0.#} s");

    // ------------------------------------------------------------------ Carpetas

    private async Task RefreshFoldersAsync()
    {
        ILibraryRepository? repo = Ui?.Library;
        if (repo is null)
        {
            return;
        }

        IReadOnlyList<LibraryFolder> folders;
        try
        {
            folders = await Task.Run(async () => await repo.GetFoldersAsync(default).ConfigureAwait(false)).ConfigureAwait(true);
        }
        catch (InvalidOperationException)
        {
            return; // biblioteca aún sin inicializar
        }

        UiFactory.ClearChildren(_folders);
        if (folders.Count == 0)
        {
            _folders.AddChild(UiFactory.Paragraph("No hay carpetas. Añade una para empezar.", ThemeNames.SubtitleLabel));
        }

        foreach (LibraryFolder folder in folders)
        {
            LibraryFolder f = folder;
            var enabled = new ToggleSwitch { On = f.IsEnabled, TooltipText = "Incluir en la biblioteca" };
            enabled.Toggled += on => _ = SetFolderEnabledAsync(f, on);
            IconButton remove = UiFactory.Icon(IconKind.Delete, "Quitar carpeta", () => ConfirmRemoveFolder(f));
            Label path = UiFactory.Label(f.Path);
            path.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            string detail = f.LastScannedUtc is { } scanned
                ? string.Concat(VolumeName(f.VolumeKind), " · escaneada ", scanned.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
                : VolumeName(f.VolumeKind);
            VBoxContainer texts = UiFactory.VBox(0, path, UiFactory.Label(detail, ThemeNames.CaptionLabel));
            texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            HBoxContainer row = UiFactory.HBox(8, new FolderGlyph(), texts, enabled, remove);
            row.CustomMinimumSize = new Vector2(0, 56);
            _folders.AddChild(row);
        }
    }

    private static string VolumeName(StorageVolumeKind kind) => kind switch
    {
        StorageVolumeKind.Internal => "Memoria interna",
        StorageVolumeKind.RemovableSd => "Tarjeta SD",
        StorageVolumeKind.Usb => "USB",
        StorageVolumeKind.Custom => "Personalizada",
        _ => "Carpeta",
    };

    private void RefreshVolumes()
    {
        IStorageVolumeProvider? volumes = Ui?.Volumes;
        if (volumes is null)
        {
            _volumes.Text = string.Empty;
            return;
        }

        var text = new System.Text.StringBuilder("Almacenamiento detectado:");
        foreach (StorageVolume v in volumes.GetVolumes())
        {
            text.Append("\n• ").Append(v.DisplayName).Append(" (").Append(VolumeName(v.Kind)).Append(") — ")
                .Append(FormatBytes(v.FreeBytes)).Append(" libres de ").Append(FormatBytes(v.TotalBytes));
        }

        _volumes.Text = text.ToString();
    }

    private static string FormatBytes(long bytes) =>
        bytes <= 0 ? "?" : bytes >= 1L << 30
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 30):0.#} GB")
            : string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 20):0} MB");

    private void AddFolder()
    {
        UiContext? ui = Ui;
        if (ui?.Library is null)
        {
            return;
        }

        // Móvil con varios volúmenes (memoria interna + SD/USB): primero se elige el volumen, porque el
        // selector de carpetas integrado no puede subir por encima de /storage para llegar a la SD.
        if (ui.IsMobile && ui.Volumes is { } volumes && volumes.GetVolumes() is { Count: > 1 } list && ui.Dialogs is { } dialogs)
        {
            string[] names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                names[i] = list[i].Kind switch
                {
                    StorageVolumeKind.Internal => "Memoria interna",
                    StorageVolumeKind.RemovableSd => "Tarjeta SD · " + list[i].DisplayName,
                    StorageVolumeKind.Usb => "USB · " + list[i].DisplayName,
                    _ => list[i].DisplayName,
                };
            }

            dialogs.Choose("¿Dónde está la carpeta?", names, index =>
            {
                if (index >= 0)
                {
                    string root = list[index].RootPath;
                    string music = System.IO.Path.Join(root, "Music");
                    FilePicker.PickDirectory(this, "Añadir carpeta de música", System.IO.Directory.Exists(music) ? music : root, path => _ = AddFolderAsync(ui, path));
                }
            });
            return;
        }

        string start = ui.Volumes is { } v && v.GetDefaultMusicDirectories() is { Count: > 0 } defaults
            ? defaults[0]
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyMusic);
        FilePicker.PickDirectory(this, "Añadir carpeta de música", start, path => _ = AddFolderAsync(ui, path));
    }

    /// <summary>
    /// «Buscar música»: pregunta al sistema dónde hay audio (Android: MediaStore, en memoria interna y SD)
    /// y añade esas carpetas. Útil si la música no está en /Music.
    /// </summary>
    private async Task DiscoverFoldersAsync()
    {
        UiContext? ui = Ui;
        if (ui?.Library is null || ui.Volumes is not { } volumes)
        {
            return;
        }

        if (MonshouNoMusic.App.AppBootstrap.Instance?.LibraryError is { } libraryError)
        {
            _scanStatus.Text = "La biblioteca no se pudo abrir (" + libraryError + "). Pulsa «Copiar diagnóstico» y envíalo.";
            return;
        }

        _scanStatus.Text = "Buscando carpetas con música…";
        try
        {
            // Nunca se queda colgado: si el sistema no responde en 30 s se avisa y se puede reintentar.
            Task<IReadOnlyList<string>> discover = Task.Run(volumes.DiscoverMusicDirectories);
            if (await Task.WhenAny(discover, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(true) != discover)
            {
                Logger.Warning(LogCategory.Storage, "Buscar música: el índice multimedia no respondió en 30 s");
                SetStatusIfAlive("El sistema no respondió al buscar música. Prueba «Añadir carpeta».");
                return;
            }

            IReadOnlyList<string> found = await discover.ConfigureAwait(true);
            if (!IsInstanceValid(this))
            {
                return;
            }

            _scanStatus.Text = string.Create(CultureInfo.CurrentCulture, $"Encontradas {found.Count} carpetas con música; añadiendo…");
            IReadOnlyList<LibraryFolder> existing = await Task.Run(async () => await ui.Library.GetFoldersAsync(default).ConfigureAwait(false)).ConfigureAwait(true);
            int added = 0;
            foreach (string folder in found)
            {
                bool covered = false;
                foreach (LibraryFolder f in existing)
                {
                    if (f.IsEnabled && Utils.IO.PathUtils.IsUnderRoot(f.Path, folder))
                    {
                        covered = true;
                        break;
                    }
                }

                if (!covered && await AddLibraryFolderAsync(ui, folder).ConfigureAwait(true))
                {
                    added++;
                }
            }

            if (!IsInstanceValid(this))
            {
                return;
            }

            await RefreshFoldersAsync().ConfigureAwait(true);
            if (added == 0)
            {
                _scanStatus.Text = found.Count == 0
                    ? "El sistema no tiene música indexada. Comprueba el permiso de «Música y audio»."
                    : "No hay carpetas nuevas: ya estaban todas. Usa «Reescanear» para buscar cambios.";
            }
            else
            {
                _scanStatus.Text = string.Create(CultureInfo.CurrentCulture, $"{added} carpetas añadidas: escaneando…");
            }
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.Storage, ex, "Buscar música falló");
            SetStatusIfAlive("No se pudo buscar música: " + ex.Message);
        }
    }

    private void SetStatusIfAlive(string text)
    {
        if (IsInstanceValid(this))
        {
            _scanStatus.Text = text;
        }
    }

    /// <summary>
    /// Copia al portapapeles un informe para soporte: versión, plataforma, permiso, volúmenes, carpetas,
    /// estado del escaneo y las últimas líneas del registro. No incluye datos personales más allá de rutas.
    /// </summary>
    private static async Task CopyDiagnosticsAsync()
    {
        UiContext? ui = Ui;
        if (ui is null)
        {
            return;
        }

        var sb = new System.Text.StringBuilder(8192);
        sb.Append("Monshou No Music ").Append(ProjectSettings.GetSetting("application/config/version").AsString())
          .Append(" · ").Append(OS.GetName()).Append(" · API ").Append(ui.Platform?.AndroidApiLevel ?? 0)
          .Append(" · ").Append(OS.GetModelName()).Append('\n');
        if (MonshouNoMusic.App.AppBootstrap.Instance is { } app)
        {
            sb.Append("Biblioteca: ").Append(app.LibraryError ?? (app.LibraryReady.IsCompletedSuccessfully && app.LibraryReady.Result ? "abierta" : "pendiente")).Append('\n');
        }

        if (OS.GetName() == "Android")
        {
            sb.Append("SQLite nativo: ").Append(MonshouNoMusic.Platform.Android.AndroidSqliteBootstrap.Report).Append('\n');
        }

        sb.Append("Permiso música: ").Append(ui.Permissions?.GetAudioReadStatus().ToString() ?? "?").Append('\n');
        if (ui.Volumes is { } volumes)
        {
            foreach (StorageVolume v in volumes.GetVolumes())
            {
                sb.Append("Volumen: ").Append(v.Kind).Append(' ').Append(v.RootPath)
                  .Append(" legible=").Append(System.IO.Directory.Exists(v.RootPath)).Append('\n');
            }
        }

        if (ui.Library is { } library)
        {
            IReadOnlyList<LibraryFolder> folders = await Task.Run(async () => await library.GetFoldersAsync(default).ConfigureAwait(false)).ConfigureAwait(true);
            foreach (LibraryFolder f in folders)
            {
                sb.Append("Carpeta: ").Append(f.Path).Append(f.IsEnabled ? "" : " (desactivada)")
                  .Append(" existe=").Append(System.IO.Directory.Exists(f.Path)).Append('\n');
            }

            int tracks = await Task.Run(async () => await library.CountTracksAsync(new TrackQuery(), default).ConfigureAwait(false)).ConfigureAwait(true);
            sb.Append("Canciones en biblioteca: ").Append(tracks).Append('\n');
        }

        if (ui.Scanner is { } scanner)
        {
            LibraryScanProgress p = scanner.Progress;
            sb.Append("Escaneo: ").Append(scanner.IsScanning ? "en curso " : "parado ").Append(p.Phase)
              .Append(" encontrados=").Append(p.FilesDiscovered).Append(" procesados=").Append(p.FilesProcessed)
              .Append(" errores=").Append(p.Errors).Append('\n');
        }

        string logPath = System.IO.Path.Combine(ui.Platform?.LogDirectory ?? string.Empty, "monshounomusic.log");
        sb.Append("--- Registro (últimas líneas) ---\n");
        try
        {
            string[] lines = await Task.Run(() => System.IO.File.Exists(logPath) ? System.IO.File.ReadAllLines(logPath) : []).ConfigureAwait(true);
            for (int i = Math.Max(0, lines.Length - 80); i < lines.Length; i++)
            {
                sb.Append(lines[i]).Append('\n');
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            sb.Append("(no se pudo leer el registro: ").Append(ex.Message).Append(")\n");
        }

        DisplayServer.ClipboardSet(sb.ToString());
        ui.Toast("Diagnóstico copiado: pégalo en tu mensaje");
    }

    private async Task AddFolderAsync(UiContext ui, string path)
    {
        if (await AddLibraryFolderAsync(ui, path).ConfigureAwait(true))
        {
            await RefreshFoldersAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Añade una carpeta vigilada (detectando su tipo de volumen) y lanza su escaneo en segundo plano.
    /// Lo usan Ajustes y el arrastrar-y-soltar de escritorio.
    /// </summary>
    public static async Task<bool> AddLibraryFolderAsync(UiContext ui, string path)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (ui.Library is null || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (MonshouNoMusic.App.AppBootstrap.Instance?.LibraryError is { } libraryError)
        {
            ui.Toast("La biblioteca no se pudo abrir: " + libraryError);
            return false;
        }

        StorageVolumeKind kind = StorageVolumeKind.Custom;
        if (ui.Volumes is { } volumes)
        {
            foreach (StorageVolume v in volumes.GetVolumes())
            {
                if (path.StartsWith(v.RootPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    kind = v.Kind;
                    break;
                }
            }
        }

        Result<LibraryFolder> added = await Task.Run(async () => await ui.Library.AddFolderAsync(path, kind, true, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (added.IsFailure)
        {
            ui.Toast(UserMessages.For(added.Error));
            return false;
        }

        ui.Toast("Carpeta añadida: escaneando…");
        if (ui.Scanner is { } scanner)
        {
            LibraryFolder folder = added.Value!;
            _ = Task.Run(() => scanner.ScanFolderAsync(folder, default));
        }

        return true;
    }

    private void ConfirmRemoveFolder(LibraryFolder folder)
    {
        UiContext? ui = Ui;
        ui?.Dialogs?.Confirm("¿Quitar carpeta?", string.Concat(folder.Path, "\n\nSus canciones se quitarán de la biblioteca. Los archivos NO se borran."), "Quitar", false, ok =>
        {
            if (ok)
            {
                _ = RemoveFolderAsync(ui, folder);
            }
        });
    }

    private async Task RemoveFolderAsync(UiContext ui, LibraryFolder folder)
    {
        Result r = await Task.Run(async () => await ui.Library!.RemoveFolderAsync(folder.Id, true, default).ConfigureAwait(false)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? "Carpeta quitada" : UserMessages.For(r.Error));
        if (r.IsSuccess)
        {
            ui.Events.LibraryChanged.Publish(new LibraryChangedEvent(TrackId.None, LibraryChangeKind.Bulk));
        }

        await RefreshFoldersAsync().ConfigureAwait(true);
    }

    private async Task SetFolderEnabledAsync(LibraryFolder folder, bool enabled)
    {
        UiContext? ui = Ui;
        if (ui?.Library is null)
        {
            return;
        }

        Result r = await Task.Run(async () => await ui.Library.SetFolderEnabledAsync(folder.Id, enabled, default).ConfigureAwait(false)).ConfigureAwait(true);
        if (r.IsFailure)
        {
            ui.Toast(UserMessages.For(r.Error));
        }
        else
        {
            Rescan(full: false);
        }
    }

    private void Rescan(bool full)
    {
        UiContext? ui = Ui;
        if (ui?.Scanner is not { } scanner)
        {
            return;
        }

        if (MonshouNoMusic.App.AppBootstrap.Instance?.LibraryError is { } libraryError)
        {
            _scanStatus.Text = "La biblioteca no se pudo abrir (" + libraryError + "). Pulsa «Copiar diagnóstico» y envíalo.";
            return;
        }

        // Los escaneos se encolan: si hay uno en curso, este empieza al terminar aquel.
        _scanStatus.Text = scanner.IsScanning ? "En cola: empieza al terminar el escaneo actual…" : "Escaneando…";
        _ = Task.Run(() => scanner.ScanAsync(full, default));
    }

    public void OnEvent(in LibraryScanProgressEvent e)
    {
        LibraryScanProgress p = e.Progress;
        _scanStatus.Text = p.Phase switch
        {
            LibraryScanPhase.Enumerating => string.Create(CultureInfo.CurrentCulture, $"Buscando archivos… {p.FilesDiscovered}"),
            LibraryScanPhase.ReadingMetadata or LibraryScanPhase.Persisting =>
                string.Create(CultureInfo.CurrentCulture, $"Leyendo etiquetas… {p.FilesProcessed}/{p.FilesDiscovered}"),
            LibraryScanPhase.PruningMissing => "Limpiando archivos desaparecidos…",
            LibraryScanPhase.Completed => string.Create(CultureInfo.CurrentCulture, $"Escaneo completado: +{p.TracksAdded} nuevas, {p.TracksUpdated} actualizadas, −{p.TracksRemoved}, {p.Errors} errores"),
            LibraryScanPhase.Cancelled => "Escaneo cancelado",
            LibraryScanPhase.Failed => "El escaneo falló (revisa los permisos)",
            _ => string.Empty,
        };
        if (p.Phase == LibraryScanPhase.Completed && IsVisibleInTree())
        {
            _ = RefreshFoldersAsync();
        }
    }

    // ------------------------------------------------------------------ Varios

    private void ClearArtworkCache()
    {
        UiContext? ui = Ui;
        if (ui?.Artwork is ArtworkTextureCache cache)
        {
            cache.Clear();
            cache.ClearDisk();
            ui.Toast("Caché de carátulas vaciada");
        }
    }

    private void RefreshPermission()
    {
        PermissionStatus status = Ui?.Permissions?.GetAudioReadStatus() ?? PermissionStatus.Unknown;
        _permission.Text = status switch
        {
            PermissionStatus.Granted => "Acceso a la música: concedido",
            PermissionStatus.Limited => "Acceso a la música: limitado",
            PermissionStatus.PermanentlyDenied => "Acceso denegado permanentemente: actívalo en los ajustes del sistema",
            PermissionStatus.Denied => "Acceso a la música: denegado",
            _ => "Acceso a la música: pendiente",
        };
    }

    private void RequestPermission()
    {
        UiContext? ui = Ui;
        if (ui?.Permissions is { } permissions)
        {
            _ = Task.Run(() => permissions.RequestAudioReadAsync(default));
        }
    }

    public void OnEvent(in PermissionChangedEvent e) => RefreshPermission();

    private static Label Header(string text)
    {
        Label label = UiFactory.Label(text, ThemeNames.TitleLabel);
        label.CustomMinimumSize = new Vector2(0, 52);
        label.VerticalAlignment = VerticalAlignment.Bottom;
        return label;
    }

}

/// <summary>Muestra de color de acento (círculo de 40 dp en área táctil de 48 dp).</summary>
public sealed partial class AccentSwatch : Button
{
    private bool _selected;

    public AccentSwatch(uint rgba)
    {
        Rgba = rgba;
        CustomMinimumSize = new Vector2(48, 48);
        ThemeTypeVariation = ThemeNames.FlatButton;
        FocusMode = FocusModeEnum.All;
        TooltipText = new Color(rgba).ToHtml(false);
    }

    public uint Rgba { get; }

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        Vector2 c = Size * 0.5f;
        DrawCircle(c, 18f, new Color(Rgba), true, -1f, true);
        if (_selected)
        {
            DrawArc(c, 22f, 0, MathF.Tau, 40, UiPalette.OnBackground, 2.5f, true);
            IconPainter.Draw(this, IconKind.Check, new Rect2(c - new Vector2(10, 10), new Vector2(20, 20)), new Color(ColorMath.OnColor(Rgba)));
        }
    }
}

/// <summary>Icono de carpeta para las filas del gestor de rutas.</summary>
public sealed partial class FolderGlyph : ThemedControl
{
    public FolderGlyph()
    {
        CustomMinimumSize = new Vector2(40, 40);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Draw() =>
        IconPainter.Draw(this, IconKind.Folder, new Rect2(8, 8, 24, 24), UiPalette.Muted);
}
