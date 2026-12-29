using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.App;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Views;
using AppLayout = MonshouNoMusic.Core.Domain.LayoutMode;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Diagnostics;

/// <summary>
/// Prueba de extremo a extremo con clics reales:
/// <c>godot --path . res://scenes/Diagnostics/UiClickTest.tscn</c> (con <c>--headless</c> o con ventana).
/// <para>
/// A diferencia de <see cref="UiSmokeTest"/>, la escena contiene <c>Main.tscn</c> instanciada DENTRO del
/// archivo .tscn, de modo que el shell entra en el árbol en la misma pasada que el autoload
/// <c>AppBootstrap</c>, exactamente igual que al abrir la aplicación. Así se detectan errores de orden de
/// arranque (servicios resueltos antes de existir) que dejan los botones sin efecto.
/// </para>
/// Todas las acciones se hacen pulsando botones con eventos de ratón (<see cref="Viewport.PushInput"/>),
/// nunca llamando a la API de los servicios: temas, acento, rotación/modo coche, navegación, reproducción,
/// nueva playlist y añadir carpeta (el diálogo de carpetas se resuelve emitiendo su señal
/// <c>dir_selected</c>, igual que hace el diálogo al aceptar). Termina con código 0 (OK) o 1 (fallo).
/// </summary>
public partial class UiClickTest : Node
{
    private int _failures;
    private MainShell? _shell;

    public override void _Ready()
    {
        Logger.Info(LogCategory.General, "CLICKTEST: inicio");
        OS.LowProcessorUsageMode = false;
        _shell = GetNodeOrNull<MainShell>("Main");
        _ = RunAsync();
    }

    private void Check(bool ok, string name)
    {
        GD.Print((ok ? "PASS " : "FAIL ") + name);
        if (!ok)
        {
            _failures++;
        }
    }

    private async Task Frames(int n)
    {
        for (int i = 0; i < n; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private async Task Seconds(double seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        await Frames(2);
    }

    /// <summary>Espera (por frames) hasta que se cumpla la condición o se agote el tiempo.</summary>
    private async Task<bool> WaitFor(Func<bool> condition, double timeoutSeconds = 5)
    {
        ulong deadline = Time.GetTicksMsec() + (ulong)(timeoutSeconds * 1000);
        while (Time.GetTicksMsec() < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Frames(1);
        }

        return condition();
    }

    private async Task Click(Vector2 at)
    {
        Viewport vp = GetViewport();
        vp.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, inLocalCoords: true);
        await Frames(1);
        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = at, GlobalPosition = at }, inLocalCoords: true);
        await Frames(1);
        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at }, inLocalCoords: true);
        await Frames(3);
    }

    /// <summary>Toque con el dedo (con emulación de ratón, como en Android).</summary>
    private async Task Tap(Vector2 at)
    {
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Pressed = true, Position = at });
        await Frames(2);
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Pressed = false, Position = at });
        await Frames(3);
    }

    /// <summary>Busca un botón visible por texto o tooltip, lo desplaza a la vista si está en un scroll y lo pulsa.</summary>
    private async Task<bool> ClickButton(string label)
    {
        BaseButton? button = FindButton(_shell!, label);
        if (button is null)
        {
            GD.Print($"  (botón «{label}» no encontrado)");
            return false;
        }

        if (FindScroll(button) is { } scroll)
        {
            scroll.EnsureControlVisible(button);
            await Frames(3);
        }

        int fired = 0;
        Action onPressed = () => fired++;
        button.Pressed += onPressed;
        await Click(button.GetGlobalRect().GetCenter());
        if (IsInstanceValid(button))
        {
            button.Pressed -= onPressed;
        }

        if (fired == 0)
        {
            GD.Print($"  (clic en «{label}» sin efecto: {button.GetPath()} rect={button.GetGlobalRect()} bajo el puntero={GetViewport().GuiGetHoveredControl()?.GetPath()} scroll={(FindScroll(button)?.GetGlobalRect())} host={(GetViewport().GuiGetHoveredControl()?.GetGlobalRect())})");
        }

        return true;
    }

    /// <summary>
    /// Arrastre con el dedo (eventos de pantalla táctil por <see cref="Input.ParseInputEvent"/>, igual que en
    /// Android) que empieza encima del chip «Pizarra»: la página debe desplazarse y el tema no debe cambiar.
    /// </summary>
    private async Task TouchScrollOverButton(UiContext ui)
    {
        if (_shell!.Navigation!.CurrentSection != Section.Settings)
        {
            await ClickButton("Ajustes");
            await Frames(5);
        }

        BaseButton? chip = FindButton(_shell, "Pizarra");
        ScrollContainer? scroll = chip is null ? null : FindScroll(chip);
        while (scroll is not null && scroll.VerticalScrollMode == ScrollContainer.ScrollMode.Disabled)
        {
            scroll = FindScroll(scroll);
        }

        if (chip is null || scroll is null)
        {
            Check(false, "táctil: chip y scroll de Ajustes encontrados");
            return;
        }

        scroll.ScrollVertical = 0;
        await Frames(3);
        ThemeMode before = ui.Theme.Mode;
        Vector2 start = chip.GetGlobalRect().GetCenter();
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Pressed = true, Position = start });
        await Frames(2);
        Vector2 p = start;
        for (int i = 0; i < 12; i++)
        {
            var step = new Vector2(0, -20);
            p += step;
            Input.ParseInputEvent(new InputEventScreenDrag { Index = 0, Position = p, Relative = step, ScreenRelative = step });
            await Frames(1);
        }

        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Pressed = false, Position = p });
        await Frames(10);
        Check(scroll.ScrollVertical > 50, $"táctil: arrastrar sobre un botón desplaza la página ({scroll.ScrollVertical} px)");
        Check(ui.Theme.Mode == before, "táctil: el botón bajo el dedo no se activa al desplazar");
        scroll.ScrollVertical = 0;
        await Frames(2);
    }

    /// <summary>
    /// 1.0.6: un toque mientras Ajustes aún se desliza por inercia solo la detiene; el botón que pasa bajo
    /// el dedo no se activa (antes abría el selector de carpetas). Y al soltar, no queda hover pegado.
    /// </summary>
    private async Task TouchFlingThenTap(UiContext ui)
    {
        ScrollContainer? scroll = FindButton(_shell!, "Pizarra") is { } chip ? FindScroll(chip) : null;
        while (scroll is not null && scroll.VerticalScrollMode == ScrollContainer.ScrollMode.Disabled)
        {
            scroll = FindScroll(scroll);
        }

        if (scroll is null)
        {
            Check(false, "táctil: scroll de Ajustes encontrado");
            return;
        }

        scroll.ScrollVertical = 0;
        await Frames(3);
        Rect2 area = scroll.GetGlobalRect();
        Vector2 p = new(area.GetCenter().X, area.End.Y - 40);
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Pressed = true, Position = p });
        await Frames(1);
        for (int i = 0; i < 8; i++)
        {
            var step = new Vector2(0, -45);
            p += step;
            Input.ParseInputEvent(new InputEventScreenDrag { Index = 0, Position = p, Relative = step, ScreenRelative = step, Velocity = new Vector2(0, -2700) });
            await Frames(1);
        }

        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Pressed = false, Position = p });
        await Frames(2);
        double moving = scroll.ScrollVertical;
        await Frames(2);
        bool stillMoving = scroll.ScrollVertical != moving;
        AppSettings before = ui.Settings!.Current;
        // Un botón que en este momento pasa por el centro del scroll: se toca justo encima de él.
        BaseButton? victim = FindFirst<BaseButton>(scroll, b => b.IsVisibleInTree() && !b.Disabled && b is not OptionButton and not ColorPickerButton and not MenuButton
            && b.GetGlobalRect().Position.Y > area.Position.Y + 20 && b.GetGlobalRect().End.Y < area.End.Y - 20);
        int victimPresses = 0;
        Action onVictim = () => victimPresses++;
        Vector2 tapAt = victim?.GetGlobalRect().GetCenter() ?? area.GetCenter();
        if (victim is not null)
        {
            victim.Pressed += onVictim;
        }

        await Tap(tapAt);
        await Frames(4);
        double stopped = scroll.ScrollVertical;
        await Frames(6);
        Check(!stillMoving || scroll.ScrollVertical == stopped, $"táctil: tocar durante la inercia detiene la página (inercia={stillMoving})");
        if (victim is not null)
        {
            victim.Pressed -= onVictim;
        }

        Check(victim is not null, $"táctil: botón bajo el dedo durante la inercia ({(victim is BaseButton vb && vb is Button bt ? bt.Text : victim?.Name ?? "ninguno")})");
        Check(victimPresses == 0 && before == ui.Settings.Current && FindFirst<FileDialog>(GetTree().Root, d => d.Visible) is null,
            "táctil: tocar durante la inercia no activa el botón que pasa bajo el dedo");
        Check(GetViewport().GuiGetHoveredControl() is not BaseButton, "táctil: al soltar el dedo no queda ningún botón resaltado (hover)");
        scroll.ScrollVertical = 0;
        await Frames(2);
    }

    private static readonly Section[] PortraitSections =
    [
        Section.Library, Section.Playlists, Section.Queue, Section.Lyrics,
        Section.Visualizer, Section.Equalizer, Section.Settings,
    ];

    private async Task CheckEmptyLibraryCentered(string where, int width)
    {
        NavigationController navigation = _shell!.Navigation!;
        navigation.ShowSection(Section.Library);
        await Frames(6);
        if (navigation.Current is not LibraryView library)
        {
            Check(false, $"{where}: biblioteca visible");
            return;
        }

        Control empty = library.EmptyState;
        bool wasVisible = empty.Visible;
        empty.Visible = true;
        await Frames(6);
        Control? stack = empty.GetParent() as Control;
        string? offender = FindHorizontalOverflow(empty, width);
        Check(offender is null, $"{where}: el aviso de biblioteca vacía cabe a lo ancho{(offender is null ? string.Empty : " (se sale: " + offender + ")")}");
        BaseButton? go = FindButton(empty, "Ir a Ajustes");
        if (go is not null && stack is not null)
        {
            Rect2 area = stack.GetGlobalRect();
            Rect2 r = go.GetGlobalRect();
            float offset = Math.Abs(r.GetCenter().X - area.GetCenter().X);
            Check(r.Position.X >= area.Position.X - 1 && r.End.X <= area.End.X + 1 && offset < 4,
                $"{where}: «Ir a Ajustes» centrado y entero (x={r.Position.X:0}–{r.End.X:0} en {area.Position.X:0}–{area.End.X:0})");
        }
        else
        {
            Check(false, $"{where}: botón «Ir a Ajustes» encontrado");
        }

        string captureDir = OS.GetEnvironment("MNM_CAPTURE_DIR");
        if (captureDir.Length > 0)
        {
            RenderingServer.ForceDraw();
            GetViewport().GetTexture().GetImage().SavePng(Path.Join(captureDir, $"biblioteca_vacia_{width}.png"));
        }

        empty.Visible = wasVisible;
        await Frames(2);
    }

    private async Task RapidNextTaps(UiContext ui)
    {
        var playback = ui.Playback;
        if (playback is null)
        {
            Check(false, "ráfaga de «Siguiente»: reproductor disponible");
            return;
        }

        var engine = AppBootstrap.Instance!.Services.Get<MonshouNoMusic.Core.Contracts.Audio.IAudioEngine>();
        if (engine.State != PlaybackState.Playing)
        {
            playback.TogglePlayPause();
            await WaitFor(() => engine.State == PlaybackState.Playing, 5);
        }

        BaseButton? next = FindButton(_shell!, "Siguiente");
        if (next is null)
        {
            Check(false, "ráfaga de «Siguiente»: botón encontrado");
            return;
        }

        int fired = 0;
        Action onPressed = () => fired++;
        next.Pressed += onPressed;
        for (int i = 0; i < 30; i++)
        {
            await Tap(next.GetGlobalRect().GetCenter());
        }

        next.Pressed -= onPressed;
        bool settled = await WaitFor(() => engine.State == PlaybackState.Playing && engine.Snapshot.PositionSeconds > 0.2
                                           && engine.Snapshot.CurrentTrack == playback.Queue.Current, 8);
        Check(fired >= 25 && settled, $"ráfaga de 30 toques en «Siguiente»: sigue sonando la pista de la cola ({fired} pulsaciones, estado {engine.State}, suena {engine.Snapshot.CurrentTrack.Value}, cola {playback.Queue.Current.Value})");
        playback.Pause();
        await Frames(4);
    }

    /// <summary>
    /// Busca el primer control visible cuyo borde derecho sobrepasa el ancho de la ventana. Lo que
    /// queda dentro de un <see cref="ScrollContainer"/> con desplazamiento horizontal se ignora
    /// (desbordar ahí es intencionado).
    /// </summary>
    private async Task CheckFeatures110(UiContext ui, int width)
    {
        NavigationController navigation = _shell!.Navigation!;
        IPlaybackController playback = ui.Playback!;

        // ---- Carpetas
        navigation.ShowSection(Section.Library);
        await Frames(5);
        Check(await ClickButton("Carpetas"), "carpetas: pestaña Carpetas");
        GroupCell? folder = null;
        Check(await WaitFor(() => (folder = FindFirst<GroupCell>(_shell, c => c.IsVisibleInTree() && c.BoundIndex >= 0)) is not null, 10), "carpetas: se listan las carpetas con música");
        string? offender = FindHorizontalOverflow(_shell, width);
        Check(offender is null, $"vertical 360 dp: Carpetas cabe a lo ancho{(offender is null ? string.Empty : " (se sale: " + offender + ")")}");
        if (folder is not null)
        {
            await Tap(folder.GetGlobalRect().GetCenter());
            Check(await WaitFor(() => navigation.Current is TrackListPage p && FindFirst<TrackRow>(p, r => r.IsVisibleInTree() && r.BoundIndex >= 0) is not null, 10), "carpetas: tocar una carpeta muestra sus canciones");
            if (navigation.Current is TrackListPage)
            {
                navigation.Back();
                await Frames(6);
            }
        }

        Check(await ClickButton("Canciones"), "carpetas: volver a Canciones");

        // ---- Estadísticas
        navigation.ShowSection(Section.Settings);
        await Frames(6);
        var stats = new StatsView();
        navigation.Push(stats);
        Check(await WaitFor(() => stats.Shown is not null, 10), "estadísticas: se calculan");
        await Frames(6);
        Check(stats.Shown is { LibraryTracks: > 0 }, $"estadísticas: cuenta la biblioteca ({stats.Shown?.LibraryTracks} canciones, {stats.Shown?.Plays} reproducciones)");
        offender = FindHorizontalOverflow(_shell, width);
        Check(offender is null, $"vertical 360 dp: Estadísticas cabe a lo ancho{(offender is null ? string.Empty : " (se sale: " + offender + ")")}");
        stats.SetPeriod(StatsPeriod.AllTime);
        Check(await WaitFor(() => stats.Shown is { Period: StatsPeriod.AllTime }, 10), "estadísticas: cambiar de periodo");
        Check(stats.Shown is { Plays: > 0, TopTracks.Count: > 0 }, "estadísticas: «Todo» muestra lo ya reproducido en esta prueba");
        navigation.Back();
        await Frames(6);

        // ---- Temporizador de apagado
        PlaybackExtras.ShowSleepTimer(ui);
        await Frames(4);
        Check(ui.Dialogs is { IsOpen: true }, "temporizador: se abre el diálogo");
        Check(await ClickButton("Al terminar esta canción"), "temporizador: opción «Al terminar esta canción»");
        Check(playback.SleepTimer.Mode == SleepTimerMode.EndOfTrack, "temporizador: queda en fin de canción");
        Check(ReferenceEquals(PlaybackExtras.SleepButtonText(ui), PlaybackExtras.SleepEndOfTrackText), "temporizador: el botón lo indica");
        PlaybackExtras.ShowSleepTimer(ui);
        await Frames(4);
        Check(await ClickButton("Desactivar temporizador"), "temporizador: opción «Desactivar»");
        Check(!playback.SleepTimer.IsActive, "temporizador: desactivado");

        // ---- Velocidad: se mide el avance real de la posición frente al reloj.
        TrackId[] all = await LibraryView.LoadIdsAsync(ui, TrackQuery.All with { SortBy = TrackField.Format }, default);
        var tracks = new Track?[all.Length];
        await ui.Library!.GetTracksAsync(all, tracks, default);
        Track? native = null;
        Track? managed = null;
        foreach (Track? t in tracks)
        {
            if (t is null || t.Audio.Duration.TotalSeconds < 3)
            {
                continue;
            }

            if (t.Audio.Format == AudioFormat.Flac)
            {
                managed ??= t;
            }
            else
            {
                native ??= t;
            }
        }

        foreach (Track? sample in new Track?[] { native, managed })
        {
            if (sample is null)
            {
                continue;
            }

            string kind = sample.Audio.Format.ToString();
            foreach (float speed in new[] { 1f, 2f, 0.5f })
            {
                // Se parte de parado para medir una reproducción nueva y no la cola de la anterior.
                playback.Stop();
                await WaitFor(() => ui.Engine!.State == PlaybackState.Stopped, 5);
                PlaybackExtras.SetSpeed(ui, speed);
                await Frames(2);
                playback.PlayQueue([sample.Id], 0);
                bool started = await WaitFor(() => ui.Engine!.Snapshot is { State: PlaybackState.Playing, PositionSeconds: > 0.05 and < 1.5 } s && s.CurrentTrack == sample.Id, 10);
                double p0 = ui.Engine!.Snapshot.PositionSeconds;
                ulong t0 = Time.GetTicksUsec();
                await Seconds(0.7);
                double p1 = ui.Engine.Snapshot.PositionSeconds;
                double rate = (p1 - p0) / ((Time.GetTicksUsec() - t0) / 1_000_000.0);
                Check(started && rate > speed * 0.8 && rate < speed * 1.2, $"velocidad {speed}× ({kind}): la posición avanza a {rate:0.00}×");
                Check(Math.Abs(playback.PlaybackSpeed - speed) < 0.001f, $"velocidad {speed}× ({kind}): el controlador la comunica a la notificación");
            }
        }

        PlaybackExtras.SetSpeed(ui, 1f);
        Check(native is not null, "velocidad: hay una pista nativa para medir");

        // Godot acelera de verdad con PitchScale: una pista nativa a 2× termina en la mitad de tiempo.
        if (native is not null && native.Audio.Format is AudioFormat.Wav or AudioFormat.Mp3 or AudioFormat.OggVorbis)
        {
            playback.Stop();
            await Frames(4);
            string file = native.Location.FilePath;
            using AudioStream stream = native.Audio.Format switch
            {
                AudioFormat.Mp3 => AudioStreamMP3.LoadFromFile(file),
                AudioFormat.OggVorbis => AudioStreamOggVorbis.LoadFromFile(file),
                _ => AudioStreamWav.LoadFromFile(file),
            };
            var player = new AudioStreamPlayer { Stream = new AudioStreamPolyphonic(), PitchScale = 2f };
            AddChild(player);
            player.Play();
            var poly = (AudioStreamPlaybackPolyphonic)player.GetStreamPlayback();
            double length = stream.GetLength();
            ulong begin = Time.GetTicksUsec();
            long id = poly.PlayStream(stream);
            await WaitFor(() => !poly.IsStreamPlaying(id), length + 2);
            double took = (Time.GetTicksUsec() - begin) / 1_000_000.0;
            Check(took > length * 0.4 && took < length * 0.65, $"velocidad 2×: una pista de {length:0.0} s suena en {took:0.0} s");
            player.Stop();
            player.QueueFree();
            await Frames(2);
        }

        // ---- Temporizador con tiempo: pausa sola.
        if (native is not null)
        {
            playback.PlayQueue([native.Id], 0);
            await WaitFor(() => ui.Engine!.State == PlaybackState.Playing, 10);
            playback.StartSleepTimer(TimeSpan.FromSeconds(1));
            Check(playback.SleepTimer.Mode == SleepTimerMode.Timed, "temporizador: cuenta atrás en marcha");
            Check(await WaitFor(() => ui.Engine!.State == PlaybackState.Paused, 6), "temporizador: pausa la música al cumplirse");
            Check(!playback.SleepTimer.IsActive, "temporizador: se apaga tras pausar");
        }
    }

    private static string? FindHorizontalOverflow(Node node, int width)
    {
        if (node is ScrollContainer sc && sc.HorizontalScrollMode != ScrollContainer.ScrollMode.Disabled)
        {
            return null;
        }

        if (node is Control c)
        {
            if (!c.IsVisibleInTree())
            {
                return null;
            }

            Rect2 r = c.GetGlobalRect();
            if (r.Size.X > 0 && r.End.X > width + 1)
            {
                // Se informa del más profundo: es el que fuerza el ancho.
                foreach (Node child in node.GetChildren())
                {
                    string? deeper = FindHorizontalOverflow(child, width);
                    if (deeper is not null)
                    {
                        return deeper;
                    }
                }

                string label = c is Button b ? $" «{b.Text}»" : c is Label l ? $" «{l.Text}»" : string.Empty;
                return $"{c.GetType().Name}{label} x={r.Position.X:0} w={r.Size.X:0} min={c.GetCombinedMinimumSize().X:0} @ {c.GetPath()}";
            }
        }

        foreach (Node child in node.GetChildren())
        {
            string? found = FindHorizontalOverflow(child, width);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void DumpMinWidths(Node n, int depth)
    {
        if (depth > 40 || n is not Control c || !c.IsVisibleInTree())
        {
            return;
        }

        float min = c.GetCombinedMinimumSize().X;
        if (min > 200)
        {
            string label = c is Button b ? b.Text : c is Label l ? l.Text : string.Empty;
            GD.Print($"MINW {new string(' ', depth)}{c.GetType().Name} '{label}' min={min:0}");
        }

        foreach (Node child in n.GetChildren())
        {
            DumpMinWidths(child, depth + 1);
        }
    }

    /// <summary>Ancho mínimo que pide el contenido de una vista: el de su <see cref="MarginContainer"/> raíz.</summary>
    private static float RootMarginMinWidth(Control view)
    {
        foreach (Node child in view.GetChildren())
        {
            if (child is MarginContainer margin)
            {
                return margin.GetCombinedMinimumSize().X;
            }
        }

        return float.MaxValue;
    }

    private static BaseButton? FindButton(Node root, string label)
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is BaseButton b && b.IsVisibleInTree() &&
                ((b is Button { Text: var text } && text == label) || b.TooltipText == label))
            {
                return b;
            }

            if (child is CanvasItem { Visible: false })
            {
                continue;
            }

            if (FindButton(child, label) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static ScrollContainer? FindScroll(Node node)
    {
        for (Node? p = node.GetParent(); p is not null; p = p.GetParent())
        {
            if (p is ScrollContainer s)
            {
                return s;
            }
        }

        return null;
    }

    private static T? FindFirst<T>(Node root, Func<T, bool> predicate) where T : Node
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is T t && predicate(t))
            {
                return t;
            }

            if (FindFirst(child, predicate) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private async Task RunAsync()
    {
        try
        {
            Check(_shell is not null, "Main.tscn instanciada en la escena (mismo orden de arranque que la app)");
            if (_shell is null)
            {
                return;
            }

            Task init = _shell.Initialized;
            await WaitFor(() => init.IsCompleted, 20);
            Check(init.IsCompletedSuccessfully, "shell inicializado");
            UiContext? ui = _shell.Context;
            Check(ui is not null, "contexto de UI creado");
            if (ui is null)
            {
                return;
            }

            // ---- Cableado de servicios (el fallo original: todos eran null y ningún botón hacía nada)
            Check(ui.Settings is not null && ui.SettingsCoordinator is not null, "ajustes conectados a la UI");
            Check(ui.Library is not null && ui.Scanner is not null, "biblioteca y escáner conectados a la UI");
            Check(ui.Playback is not null && ui.Engine is not null && ui.Equalizer is not null, "reproducción y ecualizador conectados a la UI");
            Check(ui.Playlists is not null && ui.Files is not null && ui.MetadataEditor is not null, "playlists, archivos y editor conectados a la UI");

            Window window = GetWindow();
            window.MinSize = Vector2I.Zero;
            window.Size = new Vector2I(1280, 800);
            await Frames(10);

            // ---- Biblioteca: las filas aparecen tras el escaneo inicial
            Check(await ClickButton("Biblioteca"), "clic en Biblioteca");
            bool rows = await WaitFor(() => FindFirst<TrackRow>(_shell, r => r.IsVisibleInTree() && r.BoundIndex >= 0) is not null, 15);
            Check(rows, "la biblioteca muestra canciones");

            // ---- Álbumes: abrir un álbum muestra sus canciones
            Check(await ClickButton("Álbumes"), "clic en la pestaña Álbumes");
            GroupCell? album = null;
            await WaitFor(() => (album = FindFirst<GroupCell>(_shell, c => c.IsVisibleInTree() && c.BoundIndex >= 0)) is not null, 10);
            if (album is not null)
            {
                await Click(album.GetGlobalRect().GetCenter());
                Check(await WaitFor(() => _shell.Navigation!.Current is TrackListPage, 5), "clic en un álbum → se abre su página");
                Check(await WaitFor(() => _shell.Navigation!.Current is TrackListPage p && FindFirst<TrackRow>(p, r => r.IsVisibleInTree() && r.BoundIndex >= 0) is not null, 10), "la página del álbum muestra sus canciones");
                _shell.Navigation!.Back();
                await Frames(5);
            }
            else
            {
                Check(false, "álbum encontrado en la pestaña Álbumes");
            }

            Check(await ClickButton("Canciones"), "volver a la pestaña Canciones");
            await Frames(5);

            // ---- Reproducir con un clic en la fila
            if (FindFirst<TrackRow>(_shell, r => r.IsVisibleInTree() && r.BoundIndex == 0) is { } row)
            {
                Rect2 rect = row.GetGlobalRect();
                await Click(new Vector2(rect.Position.X + 120, rect.GetCenter().Y));
                Check(await WaitFor(() => ui.Playback!.CurrentTrack is not null, 5), "clic en una canción → se reproduce");
                Check(await WaitFor(() => ui.NowPlaying.TrackId.IsValid, 5), "el panel «Ahora» muestra la pista");
            }
            else
            {
                Check(false, "fila de canción encontrada");
            }

            // ---- Ajustes → tema
            Check(await ClickButton("Ajustes"), "clic en Ajustes");
            Check(await WaitFor(() => _shell.Navigation!.CurrentSection == Section.Settings), "se abre Ajustes");
            await Frames(5);
            Check(await ClickButton("Claro"), "clic en tema Claro");
            Check(await WaitFor(() => ui.Theme.Mode == ThemeMode.Light), "el tema cambia a Claro");
            Check(await WaitFor(() => ui.Settings!.Current.Theme == ThemeMode.Light), "el tema Claro se guarda en ajustes");
            await Seconds(0.6);
            Check(new Color(ui.Theme.Palette.Background).Luminance > 0.5f, "el fondo es claro tras la transición");
            Check(await ClickButton("AMOLED"), "clic en tema AMOLED");
            Check(await WaitFor(() => ui.Theme.Mode == ThemeMode.AmoledBlack), "el tema vuelve a AMOLED");

            // ---- Acento
            uint accentBefore = ui.Settings!.Current.AccentRgba;
            if (FindFirst<AccentSwatch>(_shell, s => s.IsVisibleInTree() && s.Rgba != accentBefore) is { } swatch)
            {
                await Click(swatch.GetGlobalRect().GetCenter());
                Check(await WaitFor(() => ui.Settings.Current.AccentRgba == swatch.Rgba && ui.Theme.UserAccent == swatch.Rgba), "clic en un color de acento → se aplica");
            }
            else
            {
                Check(false, "muestra de acento encontrada");
            }

            // ---- Rotación: modo coche y vuelta con Escape
            Check(await ClickButton("Coche"), "clic en orientación Coche");
            Check(await WaitFor(() => _shell.CurrentLayout == AppLayout.Car), "se activa el modo coche");
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = true });
            await Frames(2);
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = false });
            Check(await WaitFor(() => _shell.CurrentLayout != AppLayout.Car), "Escape sale del modo coche");
            await Frames(10);

            // ---- Añadir carpeta
            string extra = Path.Combine(Path.GetTempPath(), "monshou_clicktest_" + System.Environment.ProcessId);
            Directory.CreateDirectory(extra);
            IReadOnlyList<LibraryFolder> foldersBefore = await ui.Library!.GetFoldersAsync(default);
            if (_shell.Navigation!.CurrentSection != Section.Settings)
            {
                await ClickButton("Ajustes");
                await Frames(5);
            }

            Check(await ClickButton("Añadir carpeta"), "clic en Añadir carpeta");
            FileDialog? dialog = null;
            await WaitFor(() => (dialog = FindFirst<FileDialog>(GetTree().Root, _ => true)) is not null, 3);
            Check(dialog is not null, "se abre el selector de carpetas");
            if (dialog is not null)
            {
                dialog.EmitSignal(FileDialog.SignalName.DirSelected, extra);
                bool added = false;
                await WaitFor(() =>
                {
                    var t = ui.Library.GetFoldersAsync(default).AsTask();
                    added = t.IsCompletedSuccessfully && t.Result.Count == foldersBefore.Count + 1;
                    return added;
                }, 5);
                Check(added, "la carpeta elegida se añade a la biblioteca");
                foreach (LibraryFolder f in await ui.Library.GetFoldersAsync(default))
                {
                    if (f.Path == extra)
                    {
                        await ui.Library.RemoveFolderAsync(f.Id, removeTracks: true, default);
                    }
                }
            }

            // ---- Táctil: arrastrar empezando sobre un botón desplaza Ajustes y no lo pulsa
            await TouchScrollOverButton(ui);
            await TouchFlingThenTap(ui);

            // ---- Ecualizador
            Check(await ClickButton("Ecualizador"), "clic en Ecualizador");
            Check(await WaitFor(() => _shell.Navigation.CurrentSection == Section.Equalizer), "se abre el ecualizador");
            bool eqBefore = ui.Settings.Current.Audio.EqualizerEnabled;
            if (FindFirst<MonshouNoMusic.UI.Controls.ToggleSwitch>(_shell, c => c.IsVisibleInTree()) is { } eqSwitch)
            {
                await Click(eqSwitch.GetGlobalRect().GetCenter());
                Check(await WaitFor(() => ui.Settings.Current.Audio.EqualizerEnabled != eqBefore), "el interruptor del ecualizador cambia el ajuste");
            }
            else
            {
                Check(false, "interruptor del ecualizador encontrado");
            }

            // ---- Playlists: crear con el diálogo
            Check(await ClickButton("Playlists"), "clic en Playlists");
            await Frames(5);
            int playlistsBefore = (await ui.Playlists!.GetAllAsync(default)).Count;
            Check(await ClickButton("Nueva"), "clic en Nueva playlist");
            LineEdit? edit = null;
            await WaitFor(() => (edit = FindFirst<LineEdit>(_shell, e => e.IsVisibleInTree() && e.PlaceholderText == "Nombre")) is not null, 3);
            Check(edit is not null, "se abre el diálogo de nombre");
            if (edit is not null)
            {
                edit.Text = "Prueba clics";
                await ClickButton("Crear");
                bool created = false;
                await WaitFor(() =>
                {
                    var t = ui.Playlists.GetAllAsync(default).AsTask();
                    created = t.IsCompletedSuccessfully && t.Result.Count == playlistsBefore + 1;
                    return created;
                }, 5);
                Check(created, "la playlist se crea");
            }

            // ---- Playlist inteligente: la plantilla por defecto («Añadidas recientemente») tiene canciones
            Check(await ClickButton("Inteligente"), "clic en Inteligente");
            await Frames(5);
            Check(await ClickButton("Guardar"), "guardar la playlist inteligente por defecto");
            Check(await WaitFor(() => _shell.Navigation!.Current is TrackListPage p && FindFirst<TrackRow>(p, r => r.IsVisibleInTree() && r.BoundIndex >= 0) is not null, 10),
                "la playlist inteligente se abre y muestra canciones");
            GD.Print("  página actual: ", _shell.Navigation!.Current?.GetType().Name ?? "-", " ", (_shell.Navigation.Current as TrackListPage)?.Source?.Count ?? -1);
            _shell.Navigation!.Back();
            await Frames(3);

            // ---- Transporte
            Check(await ClickButton("Biblioteca"), "volver a Biblioteca");
            bool wasPlaying = ui.Engine!.Snapshot.State == PlaybackState.Playing;
            if (FindFirst<Control>(_shell, c => c.Name == "TransportBar" && c.IsVisibleInTree()) is { } bar &&
                FindFirst<BaseButton>(bar, b => b.IsVisibleInTree() && b.TooltipText is "Reproducir" or "Pausa") is { } play)
            {
                await Click(play.GetGlobalRect().GetCenter());
                Check(await WaitFor(() => (ui.Engine.Snapshot.State == PlaybackState.Playing) != wasPlaying, 3), "el botón Play/Pausa de la barra responde");
            }
            else
            {
                GD.Print("  (barra de transporte sin botón con tooltip de reproducción; se omite)");
            }

            // ---- Teléfono apaisado (poca altura): «Ajustes» se alcanza desplazando el riel
            window.Size = new Vector2I(800, 340);
            await Frames(10);
            _shell.ApplyLayout(AppLayout.Landscape);
            await Frames(10);
            Check(await ClickButton("Biblioteca"), "apaisado: clic en Biblioteca");
            Check(await ClickButton("Ajustes"), "apaisado: el riel deja llegar a Ajustes");
            Check(await WaitFor(() => _shell.Navigation.CurrentSection == Section.Settings), "apaisado: se abre Ajustes");
            // ---- Modo coche en móviles apaisados: el botón de pausa entero dentro de la pantalla
            foreach (Vector2I phone in new[] { new Vector2I(891, 411), new Vector2I(891, 370), new Vector2I(780, 340), new Vector2I(411, 891), new Vector2I(360, 780) })
            {
                window.Size = phone;
                _shell.ApplyLayout(AppLayout.Car);
                await Frames(12);
                CarModeView? car = FindFirst<CarModeView>(_shell, c => c.IsVisibleInTree());
                BaseButton? pause = car is null ? null : FindButton(car, "Reproducir") ?? FindButton(car, "Pausar");
                bool fits = pause is not null && pause.GetGlobalRect().End.Y <= phone.Y + 0.5f && pause.GetGlobalRect().Position.Y >= 0;
                Check(fits, $"modo coche {phone.X}×{phone.Y}: el botón de reproducir/pausa se ve entero{(pause is null ? " (no encontrado)" : $" (y={pause.GetGlobalRect().Position.Y:0}–{pause.GetGlobalRect().End.Y:0})")}");

                // 1.1.1: en vertical los botones pedían 544 dp y se salían por la derecha.
                float carNeeds = car is null ? float.MaxValue : RootMarginMinWidth(car);
                Check(carNeeds <= phone.X + 0.5f, $"modo coche {phone.X}×{phone.Y}: cabe a lo ancho (necesita {carNeeds:0})");
            }

            _shell.ApplyLayout(AppLayout.DesktopMultiPanel);
            await Frames(5);

            // ---- Teléfono vertical estrecho (360 dp): ninguna página debe salirse por la derecha
            window.Size = new Vector2I(360, 780);
            await Frames(10);
            _shell.ApplyLayout(AppLayout.Portrait);
            await Frames(10);
            ui.Toast("No se pudo abrir la biblioteca: SqliteException: SQLite Error 14: 'unable to open database file' en /storage/emulated/0/Android/data/com.monshou.music/files/library.db");
            foreach (Section section in PortraitSections)
            {
                _shell.Navigation.ShowSection(section);
                await Frames(8);
                if (_shell.Navigation.Current is { } page && page.GetChildCount() > 0)
                {
                    Control? first = null;
                    foreach (Node child in page.GetChildren())
                    {
                        if (child is Control { Visible: true } c && c is not MonshouNoMusic.UI.Controls.StarfieldBackground)
                        {
                            first = c;
                            break;
                        }
                    }

                    Check(first is null || first.Size.Y >= page.Size.Y - 1, $"vertical: {section} ocupa toda la altura ({first?.Size.Y:0} de {page.Size.Y:0})");
                }

                string? offender = FindHorizontalOverflow(_shell, window.Size.X);
                if (offender is not null && OS.GetEnvironment("MNM_UI_DEBUG") == "1")
                {
                    DumpMinWidths(_shell, 0);
                }

                Check(offender is null, $"vertical 360 dp: {section} cabe a lo ancho{(offender is null ? string.Empty : " (se sale: " + offender + ")")}");
            }

            // Vertical: el editor de playlist inteligente y el diálogo de importar .m3u8 caben a lo ancho.
            _shell.Navigation.ShowSection(Section.Playlists);
            await Frames(5);
            var smartEditor = new SmartPlaylistEditorView(null);
            _shell.Navigation.Push(smartEditor);
            await Frames(12);
            string? smartOffender = FindHorizontalOverflow(_shell, window.Size.X);
            ScrollContainer? smartScroll = FindFirst<ScrollContainer>(smartEditor, c => c.IsVisibleInTree());
            float smartContent = smartScroll is not null && smartScroll.GetChildCount() > 0 && smartScroll.GetChild(0) is Control inner
                ? inner.GetCombinedMinimumSize().X
                : float.MaxValue;
            Check(smartOffender is null && smartScroll is not null && smartContent <= smartScroll.Size.X + 1,
                $"vertical 360 dp: el editor de playlist inteligente cabe a lo ancho ({smartContent:0} de {smartScroll?.Size.X:0}{(smartOffender is null ? string.Empty : ", se sale: " + smartOffender)})");
            _shell.Navigation.Back();
            await Frames(8);

            FilePicker.ForceBuiltIn = true;
            FilePicker.PickFile(_shell, "Importar playlist", OS.GetUserDataDir(), ["*.m3u8, *.m3u ; Playlists M3U"], _ => { });
            await Frames(12);
            FileDialog? importDialog = FindFirst<FileDialog>(GetTree().Root, d => d.Visible);
            if (importDialog is not null)
            {
                float needed = importDialog.GetContentsMinimumSize().X;
                Check(needed <= window.Size.X - 16 && importDialog.Size.X <= window.Size.X && importDialog.Position.X >= 0,
                    $"vertical 360 dp: el diálogo de importar .m3u8 cabe a lo ancho (necesita {needed:0}, mide {importDialog.Size.X}, pantalla {window.Size.X})");
                importDialog.Hide();
                importDialog.EmitSignal(FileDialog.SignalName.Canceled);
                await Frames(6);
            }
            else
            {
                Check(false, "vertical 360 dp: el diálogo de importar .m3u8 se abre");
            }

            FilePicker.ForceBuiltIn = false;

            // Vertical: la página de un álbum también cabe y muestra sus canciones (tocando con el dedo).
            _shell.Navigation.ShowSection(Section.Library);
            await Frames(5);
            Check(await ClickButton("Álbumes"), "vertical: pestaña Álbumes");
            GroupCell? portraitAlbum = null;
            await WaitFor(() => (portraitAlbum = FindFirst<GroupCell>(_shell, c => c.IsVisibleInTree() && c.BoundIndex >= 0)) is not null, 10);
            if (portraitAlbum is not null)
            {
                await Tap(portraitAlbum.GetGlobalRect().GetCenter());
                Check(await WaitFor(() => _shell.Navigation.Current is TrackListPage p && FindFirst<TrackRow>(p, r => r.IsVisibleInTree() && r.BoundIndex >= 0) is not null, 10), "vertical: tocar un álbum muestra sus canciones");
                if (_shell.Navigation.Current is TrackListPage albumPage)
                {
                    float listHeight = albumPage.List.Size.Y;
                    Check(listHeight > albumPage.Size.Y * 0.4f, $"vertical: la lista del álbum ocupa la página ({listHeight:0} de {albumPage.Size.Y:0} dp)");
                }

                string? albumOverflow = FindHorizontalOverflow(_shell, window.Size.X);
                Check(albumOverflow is null, $"vertical 360 dp: la página del álbum cabe a lo ancho{(albumOverflow is null ? string.Empty : " (se sale: " + albumOverflow + ")")}");
                _shell.Navigation.Back();
                await Frames(5);
            }
            else
            {
                Check(false, "vertical: álbum encontrado");
            }

            Check(await ClickButton("Canciones"), "vertical: pestaña Canciones");
            await Frames(5);
            if (FindFirst<TrackRow>(_shell, r => r.IsVisibleInTree() && r.BoundIndex == 1) is { } tapRow
                && FindFirst<MonshouNoMusic.UI.Virtualization.VirtualList>(_shell, l => l.IsVisibleInTree() && l.IsAncestorOf(tapRow)) is { } tapList)
            {
                await Tap(tapRow.GetGlobalRect().GetCenter());
                await Frames(4);
                Check(tapList.SelectedIndex == -1, "vertical: tocar una canción no deja una selección fantasma");
            }
            else
            {
                Check(false, "vertical: fila tocable encontrada");
            }

            // 1.0.7: el aviso de biblioteca vacía (texto y «Ir a Ajustes») se salía por la derecha en el S25 Ultra.
            await CheckEmptyLibraryCentered("vertical 360 dp", window.Size.X);
            window.Size = new Vector2I(891, 411);
            await Frames(10);
            _shell.ApplyLayout(AppLayout.Landscape);
            await Frames(10);
            await CheckEmptyLibraryCentered("apaisado 891×411", window.Size.X);
            window.Size = new Vector2I(360, 780);
            await Frames(10);
            _shell.ApplyLayout(AppLayout.Portrait);
            await Frames(10);

            // 1.0.7: «Siguiente» pulsado muchas veces seguidas (cerraba la app en el móvil).
            await RapidNextTaps(ui);

            // 1.1.0: carpetas, estadísticas, temporizador de apagado y velocidad.
            await CheckFeatures110(ui, window.Size.X);

            // 1.1.1: la letra ocupa el ancho de la página (salía con una letra por renglón).
            _shell.Navigation.ShowSection(Section.Lyrics);
            await Frames(10);
            ScrollContainer? lyricsScroll = _shell.Navigation.Current is LyricsView lyricsPage
                ? FindFirst<ScrollContainer>(lyricsPage, s => s.GetChildCount() > 0)
                : null;
            Control? lyricsContent = lyricsScroll is null ? null : FindFirst<MarginContainer>(lyricsScroll, m => m.GetParent() == lyricsScroll);
            float lyricsWidth = lyricsContent?.Size.X ?? -1f;
            float lyricsPageWidth = lyricsScroll?.Size.X ?? float.MaxValue;
            Check(lyricsWidth >= lyricsPageWidth - 24f, $"letra: el texto ocupa el ancho de la página ({lyricsWidth:0} de {lyricsPageWidth:0})");
            _shell.Navigation.ShowSection(Section.Library);

            window.Size = new Vector2I(1280, 800);
            await Frames(10);
            _shell.ApplyLayout(AppLayout.DesktopMultiPanel);
            await Frames(10);

            // 1.1.1: el reproductor del panel derecho cabe en su ancho (pedía 368 dp de 344).
            NowPlayingView? side = FindFirst<NowPlayingView>(_shell, v => v.Name == "SideNowPlaying" && v.IsVisibleInTree());
            float sideNeeds = side is null ? float.MaxValue : RootMarginMinWidth(side);
            Check(side is not null && sideNeeds <= side.Size.X + 0.5f,
                $"escritorio: el panel derecho cabe a lo ancho{(side is null ? " (no encontrado)" : $" (necesita {sideNeeds:0}, mide {side.Size.X:0})")}");

            ui.Playback?.Stop();
            Directory.Delete(extra, recursive: true);
        }
        catch (Exception ex)
        {
            GD.PrintErr(ex.ToString());
            _failures++;
        }
        finally
        {
            GD.Print(_failures == 0 ? "CLICKTEST ALL PASS" : $"CLICKTEST FAILURES: {_failures}");
            await Frames(2);
            GetTree().Quit(_failures == 0 ? 0 : 1);
        }
    }
}
