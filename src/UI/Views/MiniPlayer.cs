using System;
using Godot;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Gestures;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Mini reproductor (64 dp) sobre la navegación inferior: toque o swipe ↑ abre el reproductor
/// completo; swipe ← / → cambia de pista. Línea de progreso Zero-GC.
/// </summary>
public sealed partial class MiniPlayer : PanelContainer
{
    private readonly ArtworkView _art = new() { CornerRadius = 6f, CustomMinimumSize = new Vector2(48, 48) };
    private readonly Label _title = new();
    private readonly Label _artist = new() { ThemeTypeVariation = ThemeNames.SubtitleLabel };
    private readonly IconButton _play = new(IconKind.Play, "Reproducir");
    private readonly IconButton _next = new(IconKind.Next, "Siguiente");
    private readonly ProgressLine _progress = new();
    private readonly SwipeArea _swipe = new() { Vertical = true, Horizontal = true };
    private PlayerBinding? _binding;

    public event Action? ExpandRequested;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            NodeLifetime.FreeDetached(_art, _title, _artist, _progress, _swipe, _play, _next);
        }
    }

    public override void _Ready()
    {
        ThemeTypeVariation = ThemeNames.BarPanel;
        CustomMinimumSize = new Vector2(0, 66);
        foreach (Label l in (ReadOnlySpan<Label>)[_title, _artist])
        {
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            l.ClipText = true;
            l.MouseFilter = MouseFilterEnum.Ignore;
        }

        VBoxContainer texts = UiFactory.VBox(0, _title, _artist);
        texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        texts.Alignment = BoxContainer.AlignmentMode.Center;
        texts.MouseFilter = MouseFilterEnum.Ignore;

        // El área de gestos cubre carátula + textos; los botones quedan fuera (reciben sus toques).
        var gestureZone = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        HBoxContainer info = UiFactory.HBox(12, _art, texts);
        info.MouseFilter = MouseFilterEnum.Ignore;
        info.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        gestureZone.AddChild(info);
        _swipe.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        gestureZone.AddChild(_swipe);
        _swipe.Gesture += OnGesture;

        HBoxContainer row = UiFactory.HBox(4, gestureZone, _play, _next);
        _progress.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        VBoxContainer root = UiFactory.VBox(6, _progress, row);
        AddChild(root);

        _binding = new PlayerBinding { Title = _title, Artist = _artist, Artwork = _art, PlayPause = _play, Progress = _progress };
        _binding.Wire(null, _next);
    }

    public override void _Process(double delta)
    {
        if (UiContext.Current is { } ui && IsVisibleInTree())
        {
            _binding?.Update(ui);
        }
    }

    private void OnGesture(GestureKind kind)
    {
        switch (kind)
        {
            case GestureKind.Tap:
            case GestureKind.SwipeUp:
                ExpandRequested?.Invoke();
                break;
            case GestureKind.SwipeLeft:
                UiContext.Current?.Playback?.Next();
                break;
            case GestureKind.SwipeRight:
                UiContext.Current?.Playback?.Previous();
                break;
            case GestureKind.LongPress when UiContext.Current?.NowPlaying.Track is { } t:
                TrackActions.ShowMenu(t);
                break;
        }
    }
}
