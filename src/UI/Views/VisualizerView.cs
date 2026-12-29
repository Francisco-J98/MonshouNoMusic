using System;
using Godot;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Visualizador de espectro a pantalla completa (barras, espejo u onda) a 60 o 120 FPS. Solo consume
/// CPU mientras está visible; la tasa elegida se guarda en <c>AudioSettings.VisualizerTargetFps</c>.
/// </summary>
public sealed partial class VisualizerView : PageView
{
    private readonly SpectrumView _spectrum = new();
    private readonly Label _title = new() { ThemeTypeVariation = ThemeNames.TitleLabel };
    private readonly Label _artist = new() { ThemeTypeVariation = ThemeNames.SubtitleLabel };
    private readonly ArtworkView _art = new() { CornerRadius = 8f, CustomMinimumSize = new Vector2(56, 56) };
    private readonly Button[] _styles = new Button[3];
    private readonly Button[] _fps = new Button[2];
    private PlayerBinding? _binding;

    public override string Title => "Visualizador";

    public override bool KeepAlive => true;

    public SpectrumView Spectrum => _spectrum;

    protected override void OnDispose() => NodeLifetime.FreeDetached(_spectrum, _title, _artist, _art);

    protected override void Build()
    {
        VBoxContainer root = UiFactory.VBox(12);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);

        string[] styleNames = ["Barras", "Espejo", "Onda"];
        // HFlowContainer: en vertical estrecho los chips de FPS bajan de línea en vez de salirse.
        var chips = new HFlowContainer();
        chips.AddThemeConstantOverride("h_separation", 8);
        chips.AddThemeConstantOverride("v_separation", 8);
        for (int i = 0; i < styleNames.Length; i++)
        {
            int style = i;
            _styles[i] = UiFactory.Chip(styleNames[i], i == 0, _ => SetStyle((SpectrumStyle)style));
            chips.AddChild(_styles[i]);
        }

        chips.AddChild(UiFactory.Spacer());
        _fps[0] = UiFactory.Chip("60 FPS", true, _ => SetFps(60));
        _fps[1] = UiFactory.Chip("120 FPS", false, _ => SetFps(120));
        chips.AddChild(_fps[0]);
        chips.AddChild(_fps[1]);
        root.AddChild(UiFactory.Margin(chips, 16, 8, 16, 0));

        _spectrum.SizeFlagsVertical = SizeFlags.ExpandFill;
        _spectrum.BarCount = 48;
        root.AddChild(UiFactory.Margin(_spectrum, 16, 8, 16, 8));
        _spectrum.GetParent<Control>().SizeFlagsVertical = SizeFlags.ExpandFill;

        foreach (Label l in (ReadOnlySpan<Label>)[_title, _artist])
        {
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            l.ClipText = true;
        }

        VBoxContainer texts = UiFactory.VBox(0, _title, _artist);
        texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        root.AddChild(UiFactory.Margin(UiFactory.HBox(12, _art, texts), 16, 0, 16, 16));
        _binding = new PlayerBinding { Title = _title, Artist = _artist, Artwork = _art };

        int fps = Ui?.SettingsCoordinator?.Current.Audio.VisualizerTargetFps ?? 60;
        SetFps(fps >= 120 ? 120 : 60, persist: false);
    }

    public override void _Process(double delta)
    {
        if (Ui is { } ui && IsVisibleInTree())
        {
            _binding?.Update(ui);
        }
    }

    private void SetStyle(SpectrumStyle style)
    {
        _spectrum.Style = style;
        for (int i = 0; i < _styles.Length; i++)
        {
            _styles[i].SetPressedNoSignal(i == (int)style);
        }
    }

    private void SetFps(int fps, bool persist = true)
    {
        _spectrum.TargetFps = fps;
        _fps[0].SetPressedNoSignal(fps == 60);
        _fps[1].SetPressedNoSignal(fps == 120);
        if (persist)
        {
            Ui?.SettingsCoordinator?.UpdateAudio(a => a with { VisualizerTargetFps = fps });
        }
    }
}
