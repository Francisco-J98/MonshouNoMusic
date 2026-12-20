using System;
using Godot;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Barra de transporte del layout multipanel (desktop/tablet): pista actual, controles, progreso con
/// tiempos, volumen y accesos a cola/letra/visualizador/ecualizador.
/// </summary>
public sealed partial class TransportBar : PanelContainer
{
    private readonly ArtworkView _art = new() { CornerRadius = 6f, CustomMinimumSize = new Vector2(56, 56) };
    private readonly Label _title = new();
    private readonly Label _artist = new() { ThemeTypeVariation = ThemeNames.SubtitleLabel };
    private readonly IconButton _play = new(IconKind.Play, "Reproducir (Espacio)", 52f) { Filled = true, IconScale = 0.45f };
    private readonly IconButton _prev = new(IconKind.Previous, "Anterior");
    private readonly IconButton _next = new(IconKind.Next, "Siguiente");
    private readonly IconButton _shuffle = new(IconKind.Shuffle, "Aleatorio");
    private readonly IconButton _repeat = new(IconKind.Repeat, "Repetir");
    private readonly IconButton _heart = new(IconKind.Heart, "Favorito");
    private readonly ValueSlider _seek = new() { CustomMinimumSize = new Vector2(0, 32) };
    private readonly Label _elapsed = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, CustomMinimumSize = new Vector2(48, 0), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Label _total = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, CustomMinimumSize = new Vector2(48, 0) };
    private readonly ValueSlider _volume = new() { CustomMinimumSize = new Vector2(110, 40) };
    private readonly IconButton _volumeIcon = new(IconKind.Volume, "Silenciar");
    private PlayerBinding? _binding;
    private float _lastVolume = -1;
    private bool _lastMuted;

    public event Action? ExpandRequested;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            NodeLifetime.FreeDetached(_art, _title, _artist, _seek, _elapsed, _total, _volume, _play, _prev, _next, _shuffle, _repeat, _heart, _volumeIcon);
        }
    }

    public override void _Ready()
    {
        ThemeTypeVariation = ThemeNames.BarPanel;
        CustomMinimumSize = new Vector2(0, 84);
        foreach (Label l in (ReadOnlySpan<Label>)[_title, _artist])
        {
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            l.ClipText = true;
        }

        var artButton = new Button { Flat = true, CustomMinimumSize = new Vector2(56, 56), TooltipText = "Abrir reproductor", ThemeTypeVariation = ThemeNames.FlatButton };
        artButton.AddChild(_art);
        _art.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        artButton.Pressed += () => ExpandRequested?.Invoke();
        VBoxContainer texts = UiFactory.VBox(0, _title, _artist);
        texts.Alignment = BoxContainer.AlignmentMode.Center;
        texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        HBoxContainer left = UiFactory.HBox(10, artButton, texts, _heart);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        left.SizeFlagsStretchRatio = 1f;

        HBoxContainer buttons = UiFactory.HBox(6, _shuffle, _prev, _play, _next, _repeat);
        buttons.Alignment = BoxContainer.AlignmentMode.Center;
        _seek.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        HBoxContainer seekRow = UiFactory.HBox(6, _elapsed, _seek, _total);
        VBoxContainer center = UiFactory.VBox(0, buttons, seekRow);
        center.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        center.SizeFlagsStretchRatio = 1.4f;

        _volume.Value = 1;
        _volume.ValueChanged += v =>
        {
            if (UiContext.Current?.Engine is { } engine)
            {
                engine.Volume = (float)v;
            }
        };
        _volume.ValueCommitted += v => UiContext.Current?.SettingsCoordinator?.UpdateAudio(a => a with { VolumeLinear = (float)v });
        _volumeIcon.Pressed += () =>
        {
            if (UiContext.Current?.Engine is { } engine)
            {
                engine.IsMuted = !engine.IsMuted;
            }
        };
        HBoxContainer right = UiFactory.HBox(2,
            UiFactory.Spacer(),
            UiFactory.Icon(IconKind.Lyrics, "Letra", () => Open(Section.Lyrics)),
            UiFactory.Icon(IconKind.Queue, "Cola", () => Open(Section.Queue)),
            UiFactory.Icon(IconKind.Equalizer, "Ecualizador", () => Open(Section.Equalizer)),
            _volumeIcon,
            _volume);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.SizeFlagsStretchRatio = 1f;

        AddChild(UiFactory.Margin(UiFactory.HBox(16, left, center, right), 12, 4, 12, 4));
        _binding = new PlayerBinding
        {
            Title = _title,
            Artist = _artist,
            Artwork = _art,
            PlayPause = _play,
            Shuffle = _shuffle,
            Repeat = _repeat,
            Favorite = _heart,
            Seek = _seek,
            Elapsed = _elapsed,
            Total = _total,
        };
        _binding.Wire(_prev, _next);
    }

    private static void Open(Section section) => UiContext.Current?.Navigation?.ShowSection(section);

    public override void _Process(double delta)
    {
        UiContext? ui = UiContext.Current;
        if (ui is null || !IsVisibleInTree())
        {
            return;
        }

        _binding?.Update(ui);
        if (ui.Engine is { } engine)
        {
            float volume = engine.Volume;
            if (!_volume.IsDragging && Math.Abs(volume - _lastVolume) > 0.001f)
            {
                _lastVolume = volume;
                _volume.Value = volume;
            }

            bool muted = engine.IsMuted;
            if (muted != _lastMuted)
            {
                _lastMuted = muted;
                _volumeIcon.Glyph = muted ? IconKind.VolumeMute : IconKind.Volume;
            }
        }
    }
}
