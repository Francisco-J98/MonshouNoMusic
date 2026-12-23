using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Letras de la pista en curso (.lrc o embebidas). Si están sincronizadas resalta la línea actual
/// (búsqueda binaria <see cref="LyricsDocument.FindLineIndex"/>, sin asignaciones por frame), hace
/// scroll suave para centrarla y permite tocar una línea para saltar a ese instante. Incluye editor LRC.
/// </summary>
public sealed partial class LyricsView : PageView, IEventListener<LyricsChangedEvent>
{
    private readonly TouchScrollContainer _scroll = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private readonly VBoxContainer _lines = new();
    private readonly Label _state = new() { ThemeTypeVariation = ThemeNames.SubtitleLabel, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<Label> _labels = [];
    private LyricsDocument _document = LyricsDocument.Empty;
    private Track? _track;
    private int _version = -1;
    private int _current = -2;
    private int _loadGeneration;
    private float _targetScroll = -1;
    private bool _userScrolling;
    private double _userScrollCooldown;

    public override string Title => "Letra";

    public override bool KeepAlive => true;

    public LyricsDocument Document => _document;

    public int CurrentLine => _current;

    protected override void Build()
    {
        VBoxContainer root = UiFactory.VBox(4);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        root.AddChild(UiFactory.Margin(UiFactory.HBox(8, UiFactory.Spacer(),
            UiFactory.Button("Editar", OpenEditor, ThemeNames.FlatButton)), 8, 0, 8, 0));
        _lines.AddThemeConstantOverride(ThemeNames.Separation, 14);
        _lines.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.SizeFlagsVertical = SizeFlags.ExpandFill;
        // El margen debe ocupar el ancho del scroll: sin ExpandFill mide su mínimo y, con ajuste de línea,
        // cada etiqueta quedaba con una letra por renglón (1.1.1).
        MarginContainer linesMargin = UiFactory.Margin(_lines, 24, 24, 24, 160);
        linesMargin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(linesMargin);
        root.AddChild(_scroll);
        // Ocupa la vista entera y centra el texto con ajuste de línea: anclado al centro sin ancho fijo se
        // salía por los lados con mensajes largos en vertical.
        _state.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _state.OffsetLeft = 24;
        _state.OffsetRight = -24;
        _state.VerticalAlignment = VerticalAlignment.Center;
        _state.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _state.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_state);
        _scroll.GuiInput += e =>
        {
            if (e is InputEventMouseButton or InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } or InputEventPanGesture)
            {
                _userScrolling = true;
                _userScrollCooldown = 3.0; // el usuario explora: no forzar el auto-scroll durante 3 s
            }
        };
        Ui?.Events.LyricsChanged.Subscribe(this);
    }

    protected override void OnDispose()
    {
        Ui?.Events.LyricsChanged.Unsubscribe(this);
        NodeLifetime.FreeDetached(_scroll, _lines, _state);
    }

    public void OnEvent(in LyricsChangedEvent e)
    {
        if (_track is not null && e.TrackId == _track.Id)
        {
            _ = LoadAsync(_track);
        }
    }

    public override void _Process(double delta)
    {
        UiContext? ui = Ui;
        if (ui is null)
        {
            return;
        }

        if (ui.NowPlaying.Version != _version)
        {
            _version = ui.NowPlaying.Version;
            Track? track = ui.NowPlaying.Track;
            if (!ReferenceEquals(track, _track))
            {
                _track = track;
                _ = LoadAsync(track);
            }
        }

        if (!IsVisibleInTree() || !_document.IsSynchronized || _labels.Count == 0)
        {
            return;
        }

        double position = ui.Engine?.Snapshot.PositionSeconds ?? 0;
        int index = _document.FindLineIndex(position + 0.15);
        if (index != _current)
        {
            Highlight(index);
        }

        if (_userScrolling)
        {
            _userScrollCooldown -= delta;
            if (_userScrollCooldown <= 0)
            {
                _userScrolling = false;
            }
        }
        else if (_targetScroll >= 0)
        {
            float currentScroll = _scroll.ScrollVertical;
            float next = Mathf.Lerp(currentScroll, _targetScroll, 1f - MathF.Exp(-8f * (float)delta));
            if (Math.Abs(next - _targetScroll) < 1f)
            {
                next = _targetScroll;
                _targetScroll = -1;
            }

            _scroll.ScrollVertical = (int)next;
        }
    }

    private void Highlight(int index)
    {
        Color normal = UiPalette.Muted;
        Color active = UiPalette.OnBackground;
        if (_current >= 0 && _current < _labels.Count)
        {
            _labels[_current].AddThemeColorOverride(ThemeNames.FontColor, normal);
        }

        _current = index;
        if (index >= 0 && index < _labels.Count)
        {
            Label label = _labels[index];
            label.AddThemeColorOverride(ThemeNames.FontColor, active);
            _targetScroll = Math.Max(0f, label.Position.Y + 24f - (_scroll.Size.Y * 0.4f));
        }
    }

    private async Task LoadAsync(Track? track)
    {
        int generation = ++_loadGeneration;
        UiContext? ui = Ui;
        LyricsDocument document = LyricsDocument.Empty;
        if (track is not null && ui?.Lyrics is { } provider)
        {
            _state.Text = "Cargando letra…";
            Result<LyricsDocument> r = await Task.Run(async () => await provider.LoadAsync(track, default).ConfigureAwait(false)).ConfigureAwait(true);
            if (r.IsSuccess)
            {
                document = r.Value!;
            }
        }

        if (generation != _loadGeneration)
        {
            return;
        }

        _document = document;
        Rebuild(track is null);
    }

    private void Rebuild(bool noTrack)
    {
        UiFactory.ClearChildren(_lines);
        _labels.Clear();
        _current = -2;
        _targetScroll = 0;
        _state.Visible = _document.IsEmpty;
        _state.Text = noTrack ? "Nada en reproducción" : "Esta canción no tiene letra.\nPulsa «Editar» para añadirla (se guarda como .lrc).";
        bool synced = _document.IsSynchronized;
        for (int i = 0; i < _document.Lines.Count; i++)
        {
            LyricsLine line = _document.Lines[i];
            var label = new Label
            {
                Text = line.Text.Length == 0 ? "♪" : line.Text,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                HorizontalAlignment = HorizontalAlignment.Left,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                MouseFilter = synced ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore,
                MouseDefaultCursorShape = synced ? CursorShape.PointingHand : CursorShape.Arrow,
            };
            label.AddThemeFontSizeOverride(ThemeNames.FontSize, synced ? 24 : 18);
            if (synced)
            {
                label.AddThemeColorOverride(ThemeNames.FontColor, UiPalette.Muted);
                double time = line.TimeSeconds;
                label.GuiInput += e =>
                {
                    if (e is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left })
                    {
                        Ui?.Playback?.Seek(time);
                        _userScrolling = false;
                    }
                };
            }

            _lines.AddChild(label);
            _labels.Add(label);
        }
    }

    private void OpenEditor()
    {
        UiContext? ui = Ui;
        Track? track = _track;
        if (ui?.Dialogs is null || ui.Lyrics is null || track is null)
        {
            return;
        }

        var editor = new TextEdit
        {
            Text = _document.IsEmpty ? string.Empty : LrcFormat.Serialize(_document),
            PlaceholderText = "[00:12.50] Primera línea\n[00:17.20] Segunda línea\n\n(o texto sin marcas de tiempo)",
            CustomMinimumSize = new Vector2(0, 280),
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        };
        Button save = UiFactory.Button("Guardar", () =>
        {
            LyricsDocument parsed = LrcFormat.Parse(editor.Text);
            ui.Dialogs.Close();
            _ = SaveAsync(ui, track, parsed);
        }, ThemeNames.AccentButton);
        Button delete = UiFactory.Button("Borrar letra", () =>
        {
            ui.Dialogs.Close();
            _ = DeleteAsync(ui, track);
        }, ThemeNames.FlatButton);
        VBoxContainer body = UiFactory.VBox(8, editor, UiFactory.HBox(8, delete, UiFactory.Spacer(), UiFactory.Button("Cancelar", ui.Dialogs.Cancel, ThemeNames.FlatButton), save));
        ui.Dialogs.Custom(string.Concat("Letra: ", track.DisplayTitle), body);
    }

    private static async Task SaveAsync(UiContext ui, Track track, LyricsDocument document)
    {
        Result<string> r = await Task.Run(() => ui.Lyrics!.SaveAsync(track, document, default)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? "Letra guardada" : UserMessages.For(r.Error));
    }

    private static async Task DeleteAsync(UiContext ui, Track track)
    {
        Result r = await Task.Run(() => ui.Lyrics!.DeleteAsync(track, default)).ConfigureAwait(true);
        ui.Toast(r.IsSuccess ? "Letra eliminada" : UserMessages.For(r.Error));
    }
}
