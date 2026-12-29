using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Gestures;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;
using AppLayout = MonshouNoMusic.Core.Domain.LayoutMode;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Diagnostics;

/// <summary>
/// Prueba de humo de la Fase 4 dentro del motor:
/// <c>godot --path . res://scenes/Diagnostics/UiSmokeTest.tscn</c> (con ventana, guarda capturas en
/// <c>user://captures</c>) o con <c>--headless</c> (sin capturas).
/// <list type="number">
/// <item>Arranca el shell completo (<c>Main.tscn</c>) y espera a la biblioteca.</item>
/// <item>Recorre los cuatro layouts (vertical, apaisado, multipanel, coche) y todas las secciones.</item>
/// <item>Abre/cierra el reproductor a pantalla completa y cambia de tema (AMOLED → Claro → Pizarra).</item>
/// <item>Lista virtualizada con 200 000 filas reales (<see cref="TrackRow"/>): comprueba que el pool no
/// crece y que 600 frames de desplazamiento cinético con re-bind continuo no asignan memoria gestionada
/// en el hilo principal (toda la UI incluida).</item>
/// </list>
/// Termina con código 0 (OK) o 1 (fallo).
/// </summary>
public partial class UiSmokeTest : Node
{
    private const int RowCount = 200_000;
    private const int WarmupFrames = 600;
    private const int MeasureFrames = 600;

    private int _failures;
    private MainShell? _shell;
    private VirtualList? _list;
    private SyntheticTracks? _source;
    private string _captures = string.Empty;
    private bool _capture;

    // Medición Zero-GC dirigida por _Process (sin await: los awaiters asignan).
    private int _measureFrame = -1;
    private long _allocStart;
    private long _bindStart;
    private int _maxPool;
    private TaskCompletionSource<long>? _measureDone;

    public override void _Ready()
    {
        Logger.Info(LogCategory.General, "SMOKE4: inicio");
        _capture = DisplayServer.GetName() != "headless";
        OS.LowProcessorUsageMode = false;
        _captures = ProjectSettings.GlobalizePath("user://captures");
        Directory.CreateDirectory(_captures);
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

    /// <summary>Pulsa, arrastra en <paramref name="steps"/> frames y suelta (coordenadas del Viewport).</summary>
    private async Task Drag(Vector2 from, Vector2 to, int steps)
    {
        Viewport vp = GetViewport();
        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = from, GlobalPosition = from }, inLocalCoords: true);
        await Frames(1);
        Vector2 step = (to - from) / steps;
        for (int i = 1; i <= steps; i++)
        {
            Vector2 p = from + (step * i);
            vp.PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p, Relative = step, ButtonMask = MouseButtonMask.Left }, inLocalCoords: true);
            await Frames(1);
        }

        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = to, GlobalPosition = to }, inLocalCoords: true);
        await Frames(1);
    }

    private async Task Press(Vector2 at, double holdSeconds)
    {
        Viewport vp = GetViewport();
        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = at, GlobalPosition = at }, inLocalCoords: true);
        if (holdSeconds > 0)
        {
            await Seconds(holdSeconds);
        }
        else
        {
            await Frames(1);
        }

        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at }, inLocalCoords: true);
        await Frames(1);
    }

    /// <summary>Gestos de la carátula (SwipeArea) con eventos reales: swipes, toque, doble toque y pulsación larga.</summary>
    private async Task SyntheticGestures()
    {
        var layer = new CanvasLayer { Layer = 101 };
        AddChild(layer);
        var area = new SwipeArea { DetectDoubleTap = true, Position = new Vector2(20, 20), Size = new Vector2(360, 360) };
        layer.AddChild(area);
        GestureKind last = GestureKind.None;
        int count = 0;
        area.Gesture += k =>
        {
            last = k;
            count++;
        };
        await Frames(3);
        Vector2 c = area.GetGlobalRect().GetCenter();

        async Task Expect(GestureKind expected, Func<Task> act, string name)
        {
            last = GestureKind.None;
            int before = count;
            await act();
            await Seconds(GestureMath.DoubleTapSeconds + 0.1);
            Check(last == expected && count == before + 1, $"gesto sintético: {name} → {last}");
        }

        await Expect(GestureKind.SwipeLeft, () => Drag(c + new Vector2(120, 0), c - new Vector2(120, 0), 6), "swipe a la izquierda (siguiente)");
        await Expect(GestureKind.SwipeRight, () => Drag(c - new Vector2(120, 0), c + new Vector2(120, 0), 6), "swipe a la derecha (anterior)");
        await Expect(GestureKind.SwipeDown, () => Drag(c - new Vector2(0, 120), c + new Vector2(0, 120), 6), "swipe hacia abajo (cerrar)");
        await Expect(GestureKind.Tap, () => Press(c, 0), "toque");
        await Expect(GestureKind.DoubleTap, async () =>
        {
            await Press(c, 0);
            await Press(c, 0);
        }, "doble toque");
        await Expect(GestureKind.LongPress, () => Press(c, GestureMath.LongPressSeconds + 0.15), "pulsación larga");

        // Arrastre lento que vuelve al origen: no debe disparar nada.
        last = GestureKind.None;
        int quiet = count;
        await Drag(c, c + new Vector2(30, 4), 30);
        await Seconds(GestureMath.DoubleTapSeconds + 0.1);
        Check(count == quiet, "arrastre corto y lento no dispara gestos");
        layer.QueueFree();
        await Frames(2);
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

    private async Task Capture(string name)
    {
        if (!_capture)
        {
            return;
        }

        // Con low_processor_mode puede no haber más frames dibujados si nada cambia: se fuerza uno.
        await Frames(2);
        RenderingServer.ForceDraw();
        Image image = GetViewport().GetTexture().GetImage();
        string path = Path.Join(_captures, name + ".png");
        image.SavePng(path);
        GD.Print("CAPTURE " + path);
    }

    private async Task Resize(int w, int h)
    {
        if (!_capture)
        {
            return;
        }

        Window window = GetWindow();
        window.MinSize = Vector2I.Zero;
        window.Size = new Vector2I(w, h);
        await Frames(8);
        GD.Print($"WINDOW {window.Size}");
    }

    private async Task RunAsync()
    {
        try
        {
            var scene = GD.Load<PackedScene>("res://scenes/Main.tscn");
            _shell = scene.Instantiate<MainShell>();
            AddChild(_shell);
            await Frames(2);
            Task init = _shell.Initialized;
            for (int i = 0; i < 600 && !init.IsCompleted; i++)
            {
                await Frames(1);
            }

            Check(init.IsCompletedSuccessfully, "shell inicializado (biblioteca + sesión)");
            Check(_shell.Context is not null && _shell.Navigation is not null, "contexto y navegación creados");
            await Frames(30);

            // ---- Layouts
            (AppLayout Layout, int W, int H)[] layouts =
            [
                (AppLayout.Portrait, 412, 892),
                (AppLayout.Landscape, 892, 412),
                (AppLayout.DesktopMultiPanel, 1280, 800),
                (AppLayout.Car, 892, 412),
            ];
            foreach ((AppLayout layout, int w, int h) in layouts)
            {
                await Resize(w, h);
                _shell.ApplyLayout(layout);
                await Frames(10);
                Check(_shell.CurrentLayout == layout, $"layout {layout}");
                await Capture("layout_" + layout.ToString().ToLowerInvariant());
            }

            await Resize(412, 892);
            _shell.ApplyLayout(AppLayout.Portrait);
            await Frames(5);

            // ---- Secciones
            foreach (Section section in Enum.GetValues<Section>())
            {
                _shell.Navigation!.ShowSection(section);
                await Frames(8);
                PageView? page = _shell.Navigation.Current;
                Check(page is not null && page.IsInsideTree() && page.IsShown && _shell.Navigation.CurrentSection == section, $"sección {section}");
                await Capture("portrait_" + section.ToString().ToLowerInvariant());
            }

            _shell.Navigation!.ShowSection(Section.Library);
            await Frames(5);
            Check(CountBoundRows(_shell.Navigation.Current) > 0, "al volver a Biblioteca las filas se re-enlazan");

            // ---- Reproductor a pantalla completa
            _shell.OpenFullPlayer();
            await Seconds(0.6);
            Check(_shell.IsFullPlayerOpen && _shell.FullPlayer.Visible, "reproductor completo abierto");
            await Capture("portrait_nowplaying");
            _shell.CloseFullPlayer();
            await Seconds(0.6);
            Check(!_shell.IsFullPlayerOpen, "reproductor completo cerrado");

            // ---- Temas
            ThemeService theme = _shell.Context!.Theme;
            theme.SetMode(ThemeMode.Light);
            await Seconds(0.7);
            Check(theme.Palette.Background == ThemePalettes.LightBase.Background && !theme.IsAnimating, "tema Claro aplicado (transición completa)");
            await Capture("portrait_library_light");
            await Resize(1280, 800);
            _shell.ApplyLayout(AppLayout.DesktopMultiPanel);
            await Frames(10);
            await Capture("desktop_library_light");
            theme.SetMode(ThemeMode.Slate);
            await Seconds(0.7);
            Check(theme.Palette.Background == ThemePalettes.SlateBase.Background, "tema Pizarra aplicado");
            await Capture("desktop_library_slate");
            theme.SetMode(ThemeMode.Stellar);
            await Seconds(0.7);
            Check(theme.Palette.Background == ThemePalettes.StellarBase.Background, "tema Estelar aplicado");
            await Capture("desktop_library_stellar");
            theme.SetMode(ThemeMode.AmoledBlack);
            await Seconds(0.7);
            Check(theme.Palette.Background == 0x000000FFu, "tema AMOLED aplicado");
            _shell.Navigation.ShowSection(Section.Equalizer);
            await Frames(8);
            await Capture("desktop_equalizer");
            _shell.Navigation.ShowSection(Section.Settings);
            await Frames(8);
            await Capture("desktop_settings");
            _shell.Navigation.ShowSection(Section.Library);
            await Frames(5);

            // ---- Lista virtualizada masiva Zero-GC
            var layer = new CanvasLayer { Layer = 100 };
            AddChild(layer);
            var holder = new PanelContainer { Theme = _shell.Context!.Theme.Theme, ThemeTypeVariation = ThemeNames.BackgroundPanel, Position = Vector2.Zero, Size = new Vector2(420, 760) };
            layer.AddChild(holder);
            _list = new VirtualList { ItemHeight = 64, CustomMinimumSize = new Vector2(420, 760) };
            holder.AddChild(_list);
            _source = new SyntheticTracks(RowCount);
            _list.Setup(_source, static () => new TrackRow());
            await Frames(10);
            Check(_list.Count == RowCount, $"lista con {RowCount} filas");
            int initialPool = _list.PooledRowCount;
            Check(initialPool is > 0 and <= 20, $"pool inicial de filas = {initialPool} (solo las visibles + margen)");

            _measureDone = new TaskCompletionSource<long>();
            _measureFrame = 0;
            long allocated = await _measureDone.Task;
            long binds = _list.BindCount - _bindStart;
            Check(_maxPool == initialPool, $"el pool no crece durante el scroll ({_maxPool})");
            Check(binds > 100, $"re-bind continuo durante el scroll ({binds} binds en {MeasureFrames} frames, offset final {_list.ScrollOffset:F0} dp)");
            Check(allocated == 0, $"Zero-GC: {MeasureFrames} frames de scroll cinético + toda la UI = {allocated} B gestionados asignados");
            await Capture("virtual_list_200k");

            // ---- Entrada sintética (Fase 5): eventos de ratón reales enrutados por el Viewport.
            // En Android los toques llegan como ratón (pointing/emulate_mouse_from_touch=true), así que
            // esto recorre el mismo camino que un dedo: Viewport → GUI → _GuiInput de cada control.
            _list.ScrollToIndex(0);
            await Frames(3);
            Vector2 listCenter = _list.GetGlobalRect().GetCenter();
            await Drag(listCenter + new Vector2(0, 200), listCenter - new Vector2(0, 200), 12);
            await Seconds(0.4);
            Check(_list.ScrollOffset > 300, $"arrastre táctil desplaza la lista ({_list.ScrollOffset:F0} dp, inercia incluida)");
            layer.QueueFree();
            await Frames(2);
            await SyntheticGestures();
        }
        catch (Exception ex)
        {
            Check(false, "excepción: " + ex);
        }

        GD.Print(_failures == 0 ? "SMOKE4: ALL PASS" : $"SMOKE4: {_failures} FAIL");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private static int CountBoundRows(Node? root)
    {
        if (root is null)
        {
            return 0;
        }

        int count = root is TrackRow { BoundIndex: >= 0 } ? 1 : 0;
        foreach (Node child in root.GetChildren(includeInternal: true))
        {
            count += CountBoundRows(child);
        }

        return count;
    }

    public override void _Process(double delta)
    {
        if (_measureFrame < 0 || _list is null)
        {
            return;
        }

        if (_measureFrame % 40 == 0)
        {
            // Alterna flings hacia abajo y arriba: re-bind constante. El calentamiento recorre el mismo
            // patrón para que las cachés legítimas (etiquetas de duración, texturas) ya estén llenas.
            _list.Fling((_measureFrame / 40) % 4 == 3 ? -9000 : 9000);
        }

        if (_measureFrame == WarmupFrames)
        {
            _allocStart = GC.GetAllocatedBytesForCurrentThread();
            _bindStart = _list.BindCount;
        }

        if (_measureFrame > WarmupFrames && _list.PooledRowCount > _maxPool)
        {
            _maxPool = _list.PooledRowCount;
        }

        _measureFrame++;
        if (_measureFrame == WarmupFrames + MeasureFrames)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread() - _allocStart;
            _measureFrame = -1;
            _measureDone?.TrySetResult(allocated);
        }
    }

    /// <summary>Fuente sintética: 1 000 pistas reales reutilizadas cíclicamente, textos precalculados.</summary>
    private sealed class SyntheticTracks : IVirtualListDataSource<Control>
    {
        private readonly Track[] _tracks = new Track[1000];
        private readonly string[] _titles = new string[1000];
        private readonly string[] _subtitles = new string[1000];

        public SyntheticTracks(int count)
        {
            Count = count;
            for (int i = 0; i < _tracks.Length; i++)
            {
                _tracks[i] = new Track
                {
                    Id = new TrackId(i + 1),
                    Location = StorageLocation.FromPath("/virtual/" + i + ".flac"),
                    Metadata = TrackMetadata.Empty with { Title = "Canción " + i, Artist = "Artista " + (i % 37), Album = "Álbum " + (i % 91) },
                    Audio = new AudioProperties(AudioFormat.Flac, TimeSpan.FromSeconds(120 + (i % 240)), 44100, 2, 16, 900),
                };
                _titles[i] = _tracks[i].Metadata.Title;
                _subtitles[i] = TrackListSource.BuildSubtitle(_tracks[i]);
            }
        }

        public int Count { get; }

        public void Bind(int index, Control row)
        {
            int k = index % _tracks.Length;
            ((TrackRow)row).Bind(index, _tracks[k], _titles[k], _subtitles[k], index == 3, false);
        }

        public void Unbind(Control row) => ((TrackRow)row).Unbind();
    }
}
