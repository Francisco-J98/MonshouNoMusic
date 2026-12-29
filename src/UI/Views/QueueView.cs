using System;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Data;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Cola de reproducción en el orden efectivo (respeta el aleatorio): saltar a una pista, subir/bajar,
/// quitar y vaciar. Virtualizada: colas de miles de pistas sin coste.
/// </summary>
public sealed partial class QueueView : PageView, IEventListener<QueueChangedEvent>
{
    private readonly VirtualList _list = new() { ItemHeight = 64f };
    private readonly Label _summary = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ClipText = true };
    private TrackListSource? _source;
    private bool _dirty = true;
    private int _nowPlayingVersion = -1;

    public override string Title => "Cola";

    public override bool KeepAlive => true;

    public TrackListSource? Source => _source;

    protected override void Build()
    {
        VBoxContainer root = UiFactory.VBox(4);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        _summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        root.AddChild(UiFactory.Margin(UiFactory.HBox(8,
            _summary,
            UiFactory.Button("Ir a la actual", ScrollToCurrent, ThemeNames.FlatButton),
            UiFactory.Button("Vaciar", ClearQueue, ThemeNames.FlatButton)), 16, 4, 8, 0));
        _list.SizeFlagsVertical = SizeFlags.ExpandFill;
        root.AddChild(_list);

        UiContext? ui = Ui;
        if (ui?.Library is null)
        {
            return;
        }

        _source = new TrackListSource(ui.Library);
        _source.PageArrived += _list.RebindVisible;
        _list.Setup(_source, () => new TrackRow { MoreRequested = (i, _) => ShowMenu(i) });
        _list.ItemActivated += index => Ui?.Playback?.PlayAt(index);
        _list.ItemContextRequested += (index, _) => ShowMenu(index);
        ui.Events.QueueChanged.Subscribe(this);
    }

    protected override void OnDispose()
    {
        Ui?.Events.QueueChanged.Unsubscribe(this);
        NodeLifetime.FreeDetached(_list, _summary);
    }

    protected override void OnShown()
    {
        _dirty = true;
    }

    public void OnEvent(in QueueChangedEvent e) => _dirty = true;

    public override void _Process(double delta)
    {
        UiContext? ui = Ui;
        if (ui is null || _source is null)
        {
            return;
        }

        if (_dirty && IsVisibleInTree())
        {
            _dirty = false;
            RebuildFromQueue(ui);
        }

        if (ui.NowPlaying.Version != _nowPlayingVersion)
        {
            _nowPlayingVersion = ui.NowPlaying.Version;
            _source.Playing = ui.NowPlaying.TrackId;
            _list.RebindVisible();
        }
    }

    private void RebuildFromQueue(UiContext ui)
    {
        if (ui.Playback is null || _source is null)
        {
            return;
        }

        // Solo al cambiar la cola (no por frame): copia de ids en un array nuevo.
        int count = ui.Playback.Queue.Count;
        var ids = new TrackId[count];
        int copied = ui.Playback.Queue.CopyTo(ids, 0);
        _source.SetIds(ids, copied);
        _list.Refresh(keepScroll: true);
        int current = ui.Playback.Queue.CurrentIndex;
        _summary.Text = copied == 0
            ? "La cola está vacía"
            : string.Concat((current + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), " de ", copied.ToString(System.Globalization.CultureInfo.CurrentCulture));
    }

    private void ScrollToCurrent()
    {
        int current = Ui?.Playback?.Queue.CurrentIndex ?? -1;
        if (current >= 0)
        {
            _list.ScrollToIndex(current, center: true);
        }
    }

    private void ClearQueue()
    {
        UiContext? ui = Ui;
        ui?.Dialogs?.Confirm("¿Vaciar la cola?", "Se detendrá la reproducción.", "Vaciar", false, ok =>
        {
            if (ok && ui.Playback is { } p)
            {
                p.Stop();
                p.Queue.Clear();
                TrackActions.PublishQueue(ui);
            }
        });
    }

    private void ShowMenu(int index)
    {
        UiContext? ui = Ui;
        if (ui?.Dialogs is null || ui.Playback is null || _source is null)
        {
            return;
        }

        Track? track = _source.TrackAt(index);
        string title = track?.DisplayTitle ?? "Pista";
        ui.Dialogs.Choose(title, ["Reproducir ahora", "Subir", "Bajar", "Quitar de la cola", "Más opciones…"], choice =>
        {
            var q = ui.Playback.Queue;
            switch (choice)
            {
                case 0:
                    ui.Playback.PlayAt(index);
                    break;
                case 1 when index > 0:
                    q.Move(index, index - 1);
                    TrackActions.PublishQueue(ui);
                    break;
                case 2 when index < q.Count - 1:
                    q.Move(index, index + 1);
                    TrackActions.PublishQueue(ui);
                    break;
                case 3:
                    {
                        bool wasCurrent = index == q.CurrentIndex;
                        q.RemoveAt(index);
                        TrackActions.PublishQueue(ui);
                        if (wasCurrent)
                        {
                            // Se quitó la pista que sonaba: la cola ya apunta a la siguiente, así que se pasa a
                            // ella. Antes seguía sonando la quitada y al terminar se saltaba una canción.
                            if (q.Count == 0)
                            {
                                ui.Playback.Stop();
                            }
                            else if (ui.Engine?.State is PlaybackState.Playing or PlaybackState.Loading)
                            {
                                ui.Playback.PlayAt(q.CurrentIndex);
                            }
                        }

                        break;
                    }
                case 4 when track is not null:
                    TrackActions.ShowMenu(track);
                    break;
            }
        }, 3);
    }
}
