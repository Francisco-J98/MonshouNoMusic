using System;
using Godot;
using Environment = System.Environment;
using Logger = MonshouNoMusic.Core.Logging.Logger;
using MonshouNoMusic.App;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Primitives;
using MonshouNoMusic.Utils.Time;

namespace MonshouNoMusic.UI.Diagnostics;

/// <summary>
/// Vista mínima de la escena principal en Fase 1: confirma que el arranque, el logger y la
/// configuración de render funcionan, y muestra contadores de GC para vigilar el Zero-GC.
/// Se sustituye por el shell de UI completo en Fase 4.
/// </summary>
public partial class BootDiagnosticsView : Control
{
    private Label _staticInfo = null!;
    private Label _liveInfo = null!;
    private RateLimiter _refresh = new(1.0);
    private int _lastGen0 = -1;
    private int _lastGen1 = -1;
    private int _lastGen2 = -1;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var background = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 32);
        margin.AddThemeConstantOverride("margin_top", 32);
        margin.AddThemeConstantOverride("margin_right", 32);
        margin.AddThemeConstantOverride("margin_bottom", 32);
        AddChild(margin);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 16);
        margin.AddChild(column);

        var title = new Label { Text = "Monshou No Music · Fase 1 (arquitectura base)" };
        title.AddThemeFontSizeOverride("font_size", 28);
        title.AddThemeColorOverride("font_color", new Color(0.486f, 0.361f, 1f));
        column.AddChild(title);

        _staticInfo = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _staticInfo.AddThemeColorOverride("font_color", Colors.White);
        column.AddChild(_staticInfo);

        _liveInfo = new Label();
        _liveInfo.AddThemeColorOverride("font_color", new Color(0.7f, 0.7f, 0.7f));
        column.AddChild(_liveInfo);

        _staticInfo.Text = BuildStaticInfo();
        RefreshLiveInfo();
    }

    public override void _Process(double delta)
    {
        if (_refresh.Tick(delta))
        {
            RefreshLiveInfo();
        }
    }

    private static string BuildStaticInfo()
    {
        var sb = new ValueStringBuilder(stackalloc char[512]);
        AppBootstrap? app = AppBootstrap.Instance;
        sb.Append("Plataforma: ");
        sb.Append(app is null ? "desconocida" : app.Platform.Kind.ToString());
        sb.Append("\nRenderer: ");
        sb.Append(RenderingServer.GetCurrentRenderingMethod());
        sb.Append(" / ");
        sb.Append(RenderingServer.GetCurrentRenderingDriverName());
        sb.Append("\n.NET: ");
        sb.Append(Environment.Version.ToString());
        if (app is not null)
        {
            sb.Append("\nDatos: ");
            sb.Append(app.Platform.DataDirectory);
            sb.Append("\nLogs: ");
            sb.Append(app.Platform.LogDirectory);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Solo reconstruye el texto (1 string) si los contadores cambiaron: con el sistema en reposo
    /// la vista no genera ninguna asignación.
    /// </summary>
    private void RefreshLiveInfo()
    {
        int gen0 = GC.CollectionCount(0);
        int gen1 = GC.CollectionCount(1);
        int gen2 = GC.CollectionCount(2);
        if (gen0 == _lastGen0 && gen1 == _lastGen1 && gen2 == _lastGen2)
        {
            return;
        }

        _lastGen0 = gen0;
        _lastGen1 = gen1;
        _lastGen2 = gen2;

        var sb = new ValueStringBuilder(stackalloc char[160]);
        sb.Append("GC gen0/1/2: ");
        sb.Append(gen0);
        sb.Append('/');
        sb.Append(gen1);
        sb.Append('/');
        sb.Append(gen2);
        sb.Append(" · logs descartados: ");
        sb.Append(Logger.DroppedCount);
        _liveInfo.Text = sb.ToString();
    }
}
