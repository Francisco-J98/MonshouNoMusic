using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;
using Logger = MonshouNoMusic.Core.Logging.Logger;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Estadísticas de escucha: totales y rankings de canciones, artistas y álbumes por periodo (semana, mes,
/// año o todo). Los datos se piden una vez por periodo en un hilo de fondo; la página no tiene trabajo por
/// frame. Tocar una canción la reproduce; tocar un artista o un álbum abre sus canciones.
/// </summary>
public sealed partial class StatsView : PageView
{
    private const int TopCount = 10;

    private static readonly string[] PeriodLabels = ["7 días", "30 días", "12 meses", "Todo"];

    private readonly Button[] _chips = new Button[PeriodLabels.Length];
    private readonly VBoxContainer _body = UiFactory.VBox(6);
    private readonly Label _note = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private CancellationTokenSource? _cts;
    private StatsPeriod _period = StatsPeriod.Month;

    public override string Title => "Estadísticas de escucha";

    /// <summary>Último resultado mostrado (para las pruebas de interfaz).</summary>
    public ListeningStats? Shown { get; private set; }

    protected override void Build()
    {
        HFlowContainer periods = UiFactory.Flow(8);
        for (int i = 0; i < _chips.Length; i++)
        {
            var period = (StatsPeriod)i;
            _chips[i] = UiFactory.Chip(PeriodLabels[i], period == _period, _ => SetPeriod(period));
            periods.AddChild(_chips[i]);
        }

        VBoxContainer content = UiFactory.VBox(8, periods, _body, _note);
        ScrollContainer scroll = UiFactory.Scroll(UiFactory.Margin(content, 16, 8, 16, 32));
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
        AddChild(scroll);
    }

    protected override void OnShown() => Reload();

    protected override void OnDispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        NodeLifetime.FreeDetached(_body, _note);
    }

    public void SetPeriod(StatsPeriod period)
    {
        _period = period;
        for (int i = 0; i < _chips.Length; i++)
        {
            _chips[i].SetPressedNoSignal(i == (int)period);
        }

        Reload();
    }

    private void Reload()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _ = LoadAsync(_period, _cts.Token);
    }

    private async Task LoadAsync(StatsPeriod period, CancellationToken ct)
    {
        UiContext? ui = Ui;
        if (ui?.Library is not { } library)
        {
            return;
        }

        try
        {
            // Las consultas agregan toda la biblioteca: fuera del hilo principal; el resultado vuelve a él.
            ListeningStats stats = await Task.Run(async () => await library.GetListeningStatsAsync(period, DateTime.UtcNow, TopCount, ct).ConfigureAwait(false), ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsInstanceValid(this))
            {
                return;
            }

            Show(ui, stats);
        }
        catch (OperationCanceledException)
        {
            // Se eligió otro periodo o se cerró la página.
        }
        catch (Exception ex)
        {
            Logger.Exception(LogCategory.UI, ex, "Estadísticas de escucha");
            if (IsInstanceValid(this))
            {
                UiFactory.ClearChildren(_body);
                _body.AddChild(UiFactory.Paragraph("No se pudieron calcular las estadísticas."));
            }
        }
    }

    private void Show(UiContext ui, ListeningStats stats)
    {
        Shown = stats;
        UiFactory.ClearChildren(_body);

        HFlowContainer cards = UiFactory.Flow(8);
        cards.AddChild(Card(stats.Plays.ToString("N0", CultureInfo.CurrentCulture), stats.Plays == 1 ? "reproducción" : "reproducciones"));
        cards.AddChild(Card(PlaybackExtras.FormatListeningTime(stats.ListenedTime), "de escucha (aprox.)"));
        cards.AddChild(Card(stats.DistinctTracks.ToString("N0", CultureInfo.CurrentCulture), stats.DistinctTracks == 1 ? "canción distinta" : "canciones distintas"));
        cards.AddChild(Card(stats.LibraryTracks.ToString("N0", CultureInfo.CurrentCulture), string.Concat("en la biblioteca · ", PlaybackExtras.FormatListeningTime(stats.LibraryDuration))));
        _body.AddChild(cards);

        if (stats.Plays == 0)
        {
            _body.AddChild(UiFactory.Paragraph(stats.Period == StatsPeriod.AllTime
                ? "Todavía no has escuchado nada. Reproduce música y vuelve por aquí."
                : "No hay reproducciones en este periodo."));
        }
        else
        {
            AddRanking(ui, "Canciones más escuchadas", stats.TopTracks, RankKind.Track);
            AddRanking(ui, "Artistas más escuchados", stats.TopArtists, RankKind.Artist);
            AddRanking(ui, "Álbumes más escuchados", stats.TopAlbums, RankKind.Album);
        }

        _note.Text = stats.Period == StatsPeriod.AllTime || stats.HistorySinceUtc is not { } since
            ? "El tiempo de escucha cuenta la duración completa de cada reproducción."
            : string.Concat(
                "Los periodos usan el historial de reproducciones, que empieza el ",
                since.ToLocalTime().ToString("d", CultureInfo.CurrentCulture),
                ". «Todo» usa el contador de cada canción. El tiempo de escucha cuenta la duración completa de cada reproducción.");
    }

    private enum RankKind : byte
    {
        Track,
        Artist,
        Album,
    }

    private void AddRanking(UiContext ui, string title, IReadOnlyList<RankedItem> items, RankKind kind)
    {
        if (items.Count == 0)
        {
            return;
        }

        Label header = UiFactory.Label(title, ThemeNames.TitleLabel);
        header.CustomMinimumSize = new Vector2(0, 48);
        header.VerticalAlignment = VerticalAlignment.Bottom;
        _body.AddChild(header);

        long max = Math.Max(1, items[0].Plays);
        for (int i = 0; i < items.Count; i++)
        {
            RankedItem item = items[i];
            int index = i;
            var row = new RankRow(i + 1, item, (float)item.Plays / max);
            row.Pressed += () => Open(ui, items, index, kind);
            _body.AddChild(row);
        }
    }

    private static void Open(UiContext ui, IReadOnlyList<RankedItem> items, int index, RankKind kind)
    {
        RankedItem item = items[index];
        switch (kind)
        {
            case RankKind.Track:
                if (ui.Playback is { } playback)
                {
                    var ids = new TrackId[items.Count];
                    for (int i = 0; i < ids.Length; i++)
                    {
                        ids[i] = items[i].Track;
                    }

                    playback.PlayQueue(ids, index);
                    TrackActions.PublishQueue(ui);
                }

                break;
            case RankKind.Artist:
                ui.Navigation?.Push(new TrackListPage(new LibraryGroup(LibraryGroupKind.Artist, item.Name, string.Empty, 0, item.Time, item.Artwork, item.Track)));
                break;
            default:
                ui.Navigation?.Push(new TrackListPage(new LibraryGroup(LibraryGroupKind.Album, item.Name, item.Detail, 0, item.Time, item.Artwork, item.Track)));
                break;
        }
    }

    private static PanelContainer Card(string value, string caption)
    {
        Label big = UiFactory.Label(value, ThemeNames.TitleLabel, ellipsis: false);
        big.AddThemeFontSizeOverride(ThemeNames.FontSize, 24);
        Label small = UiFactory.Paragraph(caption, ThemeNames.CaptionLabel);
        PanelContainer card = UiFactory.Panel(UiFactory.Margin(UiFactory.VBox(2, big, small), 4), ThemeNames.CardPanel);
        card.CustomMinimumSize = new Vector2(148, 0);
        card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return card;
    }

    /// <summary>
    /// Fila de ranking: puesto, nombre, detalle, reproducciones y una barra proporcional al primero.
    /// Es un botón (48 dp o más de alto) para que sea cómodo de tocar.
    /// </summary>
    private sealed partial class RankRow : Button
    {
        private readonly float _fraction;

        public RankRow(int rank, RankedItem item, float fraction)
        {
            _fraction = Math.Clamp(fraction, 0f, 1f);
            ThemeTypeVariation = ThemeNames.FlatButton;
            CustomMinimumSize = new Vector2(0, 60);
            SizeFlagsHorizontal = SizeFlags.ExpandFill;
            MouseDefaultCursorShape = CursorShape.PointingHand;
            ClipContents = true;

            Label number = UiFactory.Label(rank.ToString(CultureInfo.InvariantCulture), ThemeNames.SubtitleLabel);
            number.CustomMinimumSize = new Vector2(28, 0);
            number.HorizontalAlignment = HorizontalAlignment.Center;

            Label name = UiFactory.Label(item.Name.Length > 0 ? item.Name : "(sin título)");
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            VBoxContainer texts = UiFactory.VBox(0, name);
            if (item.Detail.Length > 0)
            {
                Label detail = UiFactory.Label(item.Detail, ThemeNames.CaptionLabel);
                detail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                texts.AddChild(detail);
            }

            texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            texts.Alignment = BoxContainer.AlignmentMode.Center;

            Label plays = UiFactory.Label(
                string.Concat(item.Plays.ToString("N0", CultureInfo.CurrentCulture), item.Plays == 1 ? " vez" : " veces"),
                ThemeNames.CaptionLabel, ellipsis: false);
            plays.HorizontalAlignment = HorizontalAlignment.Right;

            HBoxContainer row = UiFactory.HBox(10, number, texts, plays);
            row.MouseFilter = MouseFilterEnum.Ignore;
            MarginContainer margin = UiFactory.Margin(row, 8, 4, 12, 8);
            margin.MouseFilter = MouseFilterEnum.Ignore;
            margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            AddChild(margin);
        }

        public override void _Draw()
        {
            // Barra fina bajo la fila: proporción respecto al más escuchado.
            float width = Math.Max(0, Size.X - 56);
            var track = new Rect2(44, Size.Y - 5, width, 3);
            DrawRect(track, UiPalette.OnBackground with { A = 0.10f });
            DrawRect(track with { Size = new Vector2(width * _fraction, 3) }, UiPalette.Accent);
        }
    }
}
