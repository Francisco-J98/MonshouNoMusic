using System;
using Godot;
using MonshouNoMusic.Core.Contracts.UI;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Data;

/// <summary>
/// Fila reciclable de pista (64 dp): carátula o número, título, "artista · álbum", duración y botón
/// de opciones (48 dp). <see cref="Bind"/> no asigna memoria gestionada: todas las cadenas vienen
/// precalculadas o cacheadas y solo se reasignan si cambian de referencia. Layout manual (sin
/// contenedores) para que reciclar una fila no dispare reordenaciones.
/// </summary>
public sealed partial class TrackRow : ThemedControl, IVirtualRow
{
    private static readonly string[] Numbers = CreateNumbers();

    private readonly ArtworkView _art = new() { CornerRadius = 6f };
    private readonly Label _number = new();
    private readonly Label _title = new();
    private readonly Label _subtitle = new();
    private readonly Label _duration = new();
    private readonly IconButton _more = new(IconKind.More, "Opciones");
    private string? _titleText;
    private string? _subtitleText;
    private string? _durationText;
    private string? _numberText;
    private bool _playing;
    private bool _showNumber;

    public TrackRow()
    {
        MouseFilter = MouseFilterEnum.Pass;
        ClipContents = true;
        foreach (Label l in (ReadOnlySpan<Label>)[_number, _title, _subtitle, _duration])
        {
            l.MouseFilter = MouseFilterEnum.Ignore;
            l.ClipText = true;
            l.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            l.VerticalAlignment = VerticalAlignment.Center;
            AddChild(l);
        }

        _subtitle.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        _duration.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        _duration.HorizontalAlignment = HorizontalAlignment.Right;
        _number.ThemeTypeVariation = ThemeNames.SubtitleLabel;
        _number.HorizontalAlignment = HorizontalAlignment.Center;
        AddChild(_art);
        _more.FocusMode = FocusModeEnum.None;
        _more.Pressed += OnMorePressed;
        AddChild(_more);
        Resized += LayoutChildren;
    }

    public int BoundIndex { get; set; } = -1;

    public bool IsSelected { get; set; }

    /// <summary>Pulsado el botón de opciones: (índice, posición global).</summary>
    public Action<int, Vector2>? MoreRequested { get; set; }

    public void Bind(int index, Track? track, string title, string subtitle, bool playing, bool showNumber)
    {
        BoundIndex = index;
        _showNumber = showNumber;
        _art.Visible = !showNumber;
        _number.Visible = showNumber;
        if (track is null)
        {
            SetText(_title, ref _titleText, string.Empty);
            SetText(_subtitle, ref _subtitleText, string.Empty);
            SetText(_duration, ref _durationText, string.Empty);
            _art.Clear();
            _more.Visible = false;
        }
        else
        {
            SetText(_title, ref _titleText, title);
            SetText(_subtitle, ref _subtitleText, subtitle);
            UiContext? ui = UiContext.Current;
            string duration = ui is null ? string.Empty : ui.Durations.Get(track.Audio.Duration.TotalSeconds);
            SetText(_duration, ref _durationText, duration);
            if (showNumber)
            {
                int n = track.Metadata.TrackNumber;
                SetText(_number, ref _numberText, (uint)n < (uint)Numbers.Length ? Numbers[n] : Numbers[0]);
            }
            else
            {
                _art.SetArtwork(track.Artwork, track.Id);
            }

            _more.Visible = true;
        }

        if (_playing != playing)
        {
            _playing = playing;
            if (playing)
            {
                _title.AddThemeColorOverride(ThemeNames.FontColor, UiPalette.Accent);
            }
            else
            {
                _title.RemoveThemeColorOverride(ThemeNames.FontColor);
            }
        }

        QueueRedraw();
    }

    public void Unbind()
    {
        BoundIndex = -1;
        _art.Clear();
    }

    protected override void OnPaletteChanged()
    {
        if (_playing)
        {
            _title.AddThemeColorOverride(ThemeNames.FontColor, UiPalette.Accent);
        }
    }

    private static void SetText(Label label, ref string? cache, string value)
    {
        if (!ReferenceEquals(cache, value))
        {
            cache = value;
            label.Text = value;
        }
    }

    private void OnMorePressed()
    {
        if (BoundIndex >= 0)
        {
            MoreRequested?.Invoke(BoundIndex, _more.GetGlobalRect().GetCenter());
        }
    }

    private void LayoutChildren()
    {
        Vector2 size = Size;
        const float pad = 16f, art = 48f, gap = 12f, durationWidth = 56f, moreWidth = 48f;
        float cy = size.Y * 0.5f;
        var artRect = new Rect2(pad, cy - (art * 0.5f), art, art);
        _art.Position = artRect.Position;
        _art.Size = artRect.Size;
        _number.Position = artRect.Position;
        _number.Size = artRect.Size;
        float textX = pad + art + gap;
        float textW = Math.Max(0f, size.X - textX - durationWidth - moreWidth - 8f);
        _title.Position = new Vector2(textX, cy - 22f);
        _title.Size = new Vector2(textW, 24f);
        _subtitle.Position = new Vector2(textX, cy + 1f);
        _subtitle.Size = new Vector2(textW, 20f);
        _duration.Position = new Vector2(size.X - moreWidth - durationWidth - 4f, cy - 12f);
        _duration.Size = new Vector2(durationWidth, 24f);
        _more.Position = new Vector2(size.X - moreWidth - 4f, cy - 24f);
        _more.Size = new Vector2(moreWidth, 48f);
    }

    public override void _Draw()
    {
        if (IsSelected || _playing)
        {
            Color c = _playing ? UiPalette.Accent with { A = 0.14f } : UiPalette.OnBackground with { A = 0.06f };
            RoundedPainter.Fill(this, new Rect2(6, 2, Size.X - 12, Size.Y - 4), c, 12f);
        }

        if (_playing && !_showNumber)
        {
            RoundedPainter.Fill(this, new Rect2(6, 14, 3, Size.Y - 28), UiPalette.Accent, 2f);
        }
    }

    private static string[] CreateNumbers()
    {
        var numbers = new string[1000];
        numbers[0] = "–";
        for (int i = 1; i < numbers.Length; i++)
        {
            numbers[i] = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return numbers;
    }
}
