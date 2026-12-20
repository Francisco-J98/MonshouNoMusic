using System;
using System.Globalization;
using Godot;
using MonshouNoMusic.Audio.Dsp;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Ecualizador gráfico de 10 bandas (<c>AudioEffectEQ10</c>, Fase 2) con preamplificador ±12 dB,
/// presets integrados y activación. Los cambios suenan al instante (SetBandGainDb) y se persisten al
/// soltar el deslizador. Etiquetas de dB precalculadas (pasos de 0,5 dB): arrastrar no genera basura.
/// </summary>
public sealed partial class EqualizerView : PageView
{
    private static readonly string[] PresetNames = ["Plano", "Bass", "Treble", "Vocal", "Rock", "Electronic", "Classical", "Loudness"];
    private static readonly string[] PresetLabels = ["Plano", "Graves", "Agudos", "Voz", "Rock", "Electrónica", "Clásica", "Loudness", "Personalizado"];
    private static readonly string[] DbLabels = CreateDbLabels(withUnit: true);
    private static readonly string[] CompactDbLabels = CreateDbLabels(withUnit: false);

    private readonly ValueSlider[] _bands = new ValueSlider[EqualizerGains.BandCount];
    private readonly Label[] _bandValues = new Label[EqualizerGains.BandCount];
    private readonly ValueSlider _preamp = new() { CustomMinimumSize = new Vector2(0, 48), Bipolar = true };
    private readonly Label _preampValue = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, CustomMinimumSize = new Vector2(64, 0) };
    private readonly ToggleSwitch _enabled = new();
    private readonly OptionButton _presets = new() { CustomMinimumSize = new Vector2(180, 48) };

    public override string Title => "Ecualizador";

    public override bool KeepAlive => true;

    public ValueSlider[] Bands => _bands;

    protected override void OnDispose() => NodeLifetime.FreeDetached(_preamp, _preampValue, _enabled, _presets);

    protected override void Build()
    {
        VBoxContainer root = UiFactory.VBox(12);
        foreach (string label in PresetLabels)
        {
            _presets.AddItem(label);
        }

        _presets.ItemSelected += index => ApplyPreset((int)index);
        _enabled.Toggled += on =>
        {
            if (Ui?.Equalizer is { } eq)
            {
                eq.Enabled = on;
            }

            Persist();
        };
        root.AddChild(UiFactory.SettingRow("Ecualizador", "10 bandas, ±12 dB", _enabled));
        root.AddChild(UiFactory.SettingRow("Preajuste", null, _presets));

        HBoxContainer bands = UiFactory.HBox(2);
        bands.SizeFlagsVertical = SizeFlags.ExpandFill;
        bands.Alignment = BoxContainer.AlignmentMode.Center;
        ReadOnlySpan<float> freqs = EqualizerBands.CenterFrequenciesHz;
        for (int i = 0; i < _bands.Length; i++)
        {
            int band = i;
            var slider = new ValueSlider
            {
                Vertical = true,
                Bipolar = true,
                MinValue = -EqualizerBands.UiRangeDb,
                MaxValue = EqualizerBands.UiRangeDb,
                Step = 0.5 / (2 * EqualizerBands.UiRangeDb),
                CustomMinimumSize = new Vector2(28, 160),
                SizeFlagsVertical = SizeFlags.ExpandFill,
            };
            slider.ValueChanged += v => OnBandChanged(band, v);
            slider.ValueCommitted += _ => Persist();
            _bands[i] = slider;
            _bandValues[i] = new Label { ThemeTypeVariation = ThemeNames.CaptionLabel, HorizontalAlignment = HorizontalAlignment.Center };
            Label freq = UiFactory.Label(FormatFrequency(freqs[i]), ThemeNames.CaptionLabel, ellipsis: false);
            freq.HorizontalAlignment = HorizontalAlignment.Center;
            VBoxContainer column = UiFactory.VBox(4, _bandValues[i], slider, freq);
            column.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            column.SizeFlagsVertical = SizeFlags.ExpandFill;
            bands.AddChild(column);
        }

        PanelContainer card = UiFactory.Panel(bands, ThemeNames.CardPanel);
        card.SizeFlagsVertical = SizeFlags.ExpandFill;
        root.AddChild(card);

        _preamp.MinValue = -EqualizerBands.UiRangeDb;
        _preamp.MaxValue = EqualizerBands.UiRangeDb;
        _preamp.Step = 0.5 / (2 * EqualizerBands.UiRangeDb);
        _preamp.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _preamp.ValueChanged += v =>
        {
            if (Ui?.Equalizer is { } eq)
            {
                eq.PreampDb = (float)v;
            }

            _preampValue.Text = DbLabel(v);
            _presets.Select(PresetLabels.Length - 1);
        };
        _preamp.ValueCommitted += _ => Persist();
        root.AddChild(UiFactory.HBox(8, UiFactory.Label("Preamp", null, ellipsis: false), _preamp, _preampValue));
        root.AddChild(UiFactory.HBox(8, UiFactory.Spacer(), UiFactory.Button("Restablecer", () => ApplyPreset(0), ThemeNames.FlatButton)));

        // En apaisado de móvil la altura no alcanza: la página entera se desplaza y, si sobra
        // espacio, el ExpandFill de la tarjeta estira los sliders.
        MarginContainer margin = UiFactory.Margin(root, 16);
        margin.SizeFlagsVertical = SizeFlags.ExpandFill;
        ScrollContainer scroll = UiFactory.Scroll(margin);
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(scroll);
        LoadFromEngine();
    }

    protected override void OnShown() => LoadFromEngine();

    private void LoadFromEngine()
    {
        IEqualizer? eq = Ui?.Equalizer;
        AudioSettings? audio = Ui?.SettingsCoordinator?.Current.Audio;
        EqualizerPreset preset = eq?.CapturePreset() ?? audio?.Equalizer ?? default;
        _enabled.On = eq?.Enabled ?? audio?.EqualizerEnabled ?? false;
        for (int i = 0; i < _bands.Length; i++)
        {
            _bands[i].Value = preset.Gains[i];
            _bandValues[i].Text = CompactDbLabel(preset.Gains[i]);
            _bands[i].QueueRedraw();
        }

        _preamp.Value = preset.PreampDb;
        _preampValue.Text = DbLabel(preset.PreampDb);
        _presets.Select(MatchPreset(preset));
    }

    private void OnBandChanged(int band, double value)
    {
        Ui?.Equalizer?.SetBandGainDb(band, (float)value);
        _bandValues[band].Text = CompactDbLabel(value);
        _presets.Select(PresetLabels.Length - 1);
    }

    private void ApplyPreset(int index)
    {
        if (index < 0 || index >= PresetNames.Length)
        {
            return; // "Personalizado" no cambia nada
        }

        EqualizerPreset preset = GodotEqualizer.BuiltInPreset(PresetNames[index]);
        Ui?.Equalizer?.ApplyPreset(in preset);
        if (index > 0 && !_enabled.On)
        {
            _enabled.On = true;
            if (Ui?.Equalizer is { } eq)
            {
                eq.Enabled = true;
            }
        }

        LoadFromEngine();
        _presets.Select(index);
        Persist();
    }

    private void Persist()
    {
        IEqualizer? eq = Ui?.Equalizer;
        if (eq is null)
        {
            return;
        }

        EqualizerPreset captured = eq.CapturePreset();
        bool enabled = _enabled.On;
        Ui?.SettingsCoordinator?.UpdateAudio(a => a with { Equalizer = captured, EqualizerEnabled = enabled });
    }

    private static int MatchPreset(EqualizerPreset current)
    {
        for (int p = 0; p < PresetNames.Length; p++)
        {
            EqualizerPreset candidate = GodotEqualizer.BuiltInPreset(PresetNames[p]);
            bool same = Math.Abs(candidate.PreampDb - current.PreampDb) < 0.05f;
            for (int i = 0; same && i < EqualizerGains.BandCount; i++)
            {
                same = Math.Abs(candidate.Gains[i] - current.Gains[i]) < 0.05f;
            }

            if (same)
            {
                return p;
            }
        }

        return PresetLabels.Length - 1;
    }

    /// <summary>Etiqueta cacheada "+3.5 dB" (pasos de 0,5 dB en ±12 dB).</summary>
    public static string DbLabel(double db) => DbLabels[DbIndex(db)];

    /// <summary>Etiqueta corta (sin unidad) para las columnas de banda: caben 10 en 360 dp.</summary>
    public static string CompactDbLabel(double db) => CompactDbLabels[DbIndex(db)];

    private static int DbIndex(double db)
    {
        int index = (int)Math.Round((Math.Clamp(db, -EqualizerBands.UiRangeDb, EqualizerBands.UiRangeDb) + EqualizerBands.UiRangeDb) * 2);
        return Math.Clamp(index, 0, DbLabels.Length - 1);
    }

    private static string[] CreateDbLabels(bool withUnit)
    {
        string unit = withUnit ? " dB" : string.Empty;
        int steps = (int)(EqualizerBands.UiRangeDb * 4) + 1;
        var labels = new string[steps];
        for (int i = 0; i < steps; i++)
        {
            double db = (i / 2.0) - EqualizerBands.UiRangeDb;
            labels[i] = db == 0 ? "0" + unit : string.Create(CultureInfo.InvariantCulture, $"{db:+0.#;-0.#}{unit}");
        }

        return labels;
    }

    private static string FormatFrequency(float hz) =>
        hz >= 1000 ? string.Create(CultureInfo.InvariantCulture, $"{hz / 1000:0.#}k") : string.Create(CultureInfo.InvariantCulture, $"{hz:0}");
}
