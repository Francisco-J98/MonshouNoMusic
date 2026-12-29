using System;
using System.Buffers;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Editor de etiquetas y carátula de una pista. Guarda con <see cref="IMetadataEditor.SaveAsync"/>
/// (escritura atómica temp + replace o MediaStore en Android, Fase 3). La carátula se edita con
/// <see cref="IArtworkEditor{TTexture}"/>: cargar imagen, girar, voltear, recortar (arrastre/pellizco) o quitar.
/// Solo se reescribe la imagen si el usuario la modificó.
/// </summary>
public sealed partial class MetadataEditorView : PageView
{
    private readonly Track _track;
    private IArtworkEditor<ImageTexture>? _artwork;
    private readonly ArtworkCropper _cropper = new();
    private readonly LineEdit _title = Field("Título");
    private readonly LineEdit _artist = Field("Artista");
    private readonly LineEdit _albumArtist = Field("Artista del álbum");
    private readonly LineEdit _album = Field("Álbum");
    private readonly LineEdit _genre = Field("Género");
    private readonly LineEdit _composer = Field("Compositor");
    private readonly LineEdit _year = Field("Año", numeric: true);
    private readonly LineEdit _trackNo = Field("Nº", numeric: true);
    private readonly LineEdit _trackTotal = Field("de", numeric: true);
    private readonly LineEdit _discNo = Field("Disco", numeric: true);
    private readonly LineEdit _discTotal = Field("de", numeric: true);
    private readonly LineEdit _comment = Field("Comentario");
    private readonly TextEdit _lyrics = new() { PlaceholderText = "Letra (sin sincronizar)", CustomMinimumSize = new Vector2(0, 160), WrapMode = TextEdit.LineWrappingMode.Boundary };
    private readonly Label _artInfo = new() { ThemeTypeVariation = ThemeNames.CaptionLabel, AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button _save = new();
    private ArtworkEditKind _artworkChange = ArtworkEditKind.Keep;
    private bool _saving;

    public MetadataEditorView(Track track)
    {
        _track = track ?? throw new ArgumentNullException(nameof(track));
    }

    public override string Title => "Editar etiquetas";

    public IArtworkEditor<ImageTexture>? ArtworkEditor => _artwork;

    protected override void Build()
    {
        VBoxContainer form = UiFactory.VBox(10);

        // ---- Carátula
        form.AddChild(UiFactory.Label("Carátula", ThemeNames.TitleLabel));
        _cropper.CropChanged += MarkArtworkReplaced;
        form.AddChild(_cropper);
        form.AddChild(_artInfo);
        HBoxContainer artButtons = UiFactory.HBox(4,
            UiFactory.Button("Cambiar…", PickImage),
            UiFactory.Icon(IconKind.RotateLeft, "Girar a la izquierda", () => Transform(e => e.RotateCounterClockwise())),
            UiFactory.Icon(IconKind.RotateRight, "Girar a la derecha", () => Transform(e => e.RotateClockwise())),
            UiFactory.Icon(IconKind.Flip, "Voltear", () => Transform(e => e.FlipHorizontal())),
            UiFactory.Icon(IconKind.Add, "Acercar", () => _cropper.Zoom(0.85f)),
            UiFactory.Icon(IconKind.Search, "Alejar", () => _cropper.Zoom(1.15f)),
            UiFactory.Icon(IconKind.Refresh, "Restablecer recorte", () => Transform(e => e.ResetCrop())),
            UiFactory.Icon(IconKind.Delete, "Quitar carátula", RemoveArtwork));
        var artScroll = new TouchScrollContainer { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, 56) };
        artScroll.AddChild(artButtons);
        form.AddChild(artScroll);

        // ---- Etiquetas
        form.AddChild(UiFactory.Label("Etiquetas", ThemeNames.TitleLabel));
        form.AddChild(Row("Título", _title));
        form.AddChild(Row("Artista", _artist));
        form.AddChild(Row("Artista del álbum", _albumArtist));
        form.AddChild(Row("Álbum", _album));
        form.AddChild(Row("Género", _genre));
        form.AddChild(Row("Compositor", _composer));
        form.AddChild(Row("Año", _year));
        form.AddChild(Row("Pista", UiFactory.HBox(8, _trackNo, UiFactory.Label("/", null, false), _trackTotal)));
        form.AddChild(Row("Disco", UiFactory.HBox(8, _discNo, UiFactory.Label("/", null, false), _discTotal)));
        form.AddChild(Row("Comentario", _comment));
        form.AddChild(UiFactory.Label("Letra", ThemeNames.SubtitleLabel));
        form.AddChild(_lyrics);
        form.AddChild(UiFactory.Paragraph(string.Concat("Archivo: ", _track.Location.FilePath), ThemeNames.CaptionLabel));

        _save.Text = "Guardar";
        _save.ThemeTypeVariation = ThemeNames.AccentButton;
        _save.CustomMinimumSize = new Vector2(120, 48);
        _save.Pressed += () => _ = SaveAsync();
        form.AddChild(UiFactory.HBox(8, UiFactory.Spacer(), UiFactory.Button("Cancelar", () => Ui?.Navigation?.Back(), ThemeNames.FlatButton), _save));

        ScrollContainer scroll = UiFactory.Scroll(UiFactory.Margin(form, 16, 8, 16, 32));
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(scroll);

        Fill(_track.Metadata);
        _artwork = Ui?.ArtworkEditors?.Create();
        _cropper.SetEditor(_artwork);
        _ = LoadEmbeddedArtworkAsync();
    }

    protected override void OnDispose()
    {
        _artwork?.Dispose();
        NodeLifetime.FreeDetached(_cropper, _lyrics, _artInfo, _save);
    }

    private static LineEdit Field(string placeholder, bool numeric = false) => new()
    {
        PlaceholderText = placeholder,
        CustomMinimumSize = new Vector2(numeric ? 72 : 0, 48),
        SizeFlagsHorizontal = numeric ? SizeFlags.Fill : SizeFlags.ExpandFill,
        VirtualKeyboardType = numeric ? LineEdit.VirtualKeyboardTypeEnum.Number : LineEdit.VirtualKeyboardTypeEnum.Default,
        MaxLength = numeric ? 4 : 1024,
    };

    private static HBoxContainer Row(string label, Control field)
    {
        Label l = UiFactory.Label(label, ThemeNames.SubtitleLabel);
        l.CustomMinimumSize = new Vector2(132, 0);
        field.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return UiFactory.HBox(12, l, field);
    }

    private void Fill(TrackMetadata m)
    {
        _title.Text = m.Title;
        _artist.Text = m.Artist;
        _albumArtist.Text = m.AlbumArtist;
        _album.Text = m.Album;
        _genre.Text = m.Genre;
        _composer.Text = m.Composer;
        _year.Text = Num(m.Year);
        _trackNo.Text = Num(m.TrackNumber);
        _trackTotal.Text = Num(m.TrackTotal);
        _discNo.Text = Num(m.DiscNumber);
        _discTotal.Text = Num(m.DiscTotal);
        _comment.Text = m.Comment;
        _lyrics.Text = m.Lyrics;
    }

    private static string Num(int value) => value > 0 ? value.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static int ParseNum(LineEdit edit, int max) =>
        int.TryParse(edit.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Clamp(v, 0, max) : 0;

    private TrackMetadata Collect() => _track.Metadata with
    {
        Title = _title.Text.Trim(),
        Artist = _artist.Text.Trim(),
        AlbumArtist = _albumArtist.Text.Trim(),
        Album = _album.Text.Trim(),
        Genre = _genre.Text.Trim(),
        Composer = _composer.Text.Trim(),
        Year = ParseNum(_year, 9999),
        TrackNumber = ParseNum(_trackNo, 9999),
        TrackTotal = ParseNum(_trackTotal, 9999),
        DiscNumber = ParseNum(_discNo, 999),
        DiscTotal = ParseNum(_discTotal, 999),
        Comment = _comment.Text.Trim(),
        Lyrics = _lyrics.Text,
    };

    private async Task LoadEmbeddedArtworkAsync()
    {
        UiContext? ui = Ui;
        if (ui?.MetadataReader is not { } reader || _artwork is not { } artwork)
        {
            UpdateArtInfo();
            return;
        }

        string path = _track.Location.FilePath;
        Result<ArtworkData> art = await Task.Run(() => reader.ReadArtwork(path, default)).ConfigureAwait(true);
        if (art.IsSuccess)
        {
            try
            {
                if (artwork.Load(art.Value.Bytes).IsSuccess)
                {
                    _cropper.RefreshPreview();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(art.Value.Buffer);
            }
        }

        UpdateArtInfo();
    }

    private void UpdateArtInfo()
    {
        _artInfo.Text = _artworkChange == ArtworkEditKind.Remove
            ? "La carátula se quitará al guardar"
            : _artwork is { IsLoaded: true } artwork
                ? string.Create(CultureInfo.InvariantCulture, $"{artwork.SourceWidth}×{artwork.SourceHeight} px · recorte {(int)artwork.Crop.Size}×{(int)artwork.Crop.Size} px · arrastra para encuadrar, pellizca o usa la rueda para zoom")
                : "Sin carátula";
    }

    private void MarkArtworkReplaced()
    {
        if (_artwork is { IsLoaded: true })
        {
            _artworkChange = ArtworkEditKind.Replace;
        }

        UpdateArtInfo();
    }

    private void Transform(Action<IArtworkEditor<ImageTexture>> action)
    {
        if (_artwork is not { IsLoaded: true } artwork)
        {
            return;
        }

        action(artwork);
        _cropper.RefreshPreview();
        MarkArtworkReplaced();
    }

    private void RemoveArtwork()
    {
        _artwork?.Dispose();
        _artworkChange = ArtworkEditKind.Remove;
        _cropper.RefreshPreview();
        UpdateArtInfo();
    }

    private void PickImage()
    {
        string start = System.IO.Path.GetDirectoryName(_track.Location.FilePath) ?? string.Empty;
        FilePicker.PickFile(this, "Elegir imagen", start, ["*.jpg, *.jpeg, *.png, *.webp, *.bmp ; Imágenes"], path =>
        {
            if (_artwork is not { } artwork)
            {
                return;
            }

            Result r = artwork.LoadFile(path);
            if (r.IsFailure)
            {
                Ui?.Toast(UserMessages.For(r.Error));
                return;
            }

            _cropper.RefreshPreview();
            _artworkChange = ArtworkEditKind.Replace;
            UpdateArtInfo();
        });
    }

    private async Task SaveAsync()
    {
        UiContext? ui = Ui;
        if (_saving || ui?.MetadataEditor is null)
        {
            return;
        }

        ArtworkEdit artwork = ArtworkEdit.Keep;
        if (_artworkChange == ArtworkEditKind.Remove)
        {
            artwork = ArtworkEdit.Remove;
        }
        else if (_artworkChange == ArtworkEditKind.Replace && _artwork is { IsLoaded: true } editor)
        {
            Result<ArtworkEdit> exported = editor.Export();
            if (exported.IsFailure)
            {
                ui.Toast(UserMessages.For(exported.Error));
                return;
            }

            artwork = exported.Value;
        }

        _saving = true;
        _save.Disabled = true;
        _save.Text = "Guardando…";
        TrackMetadata metadata = Collect();
        MetadataEditOutcome outcome = await Task.Run(() => ui.MetadataEditor.SaveAsync(_track, metadata, artwork, default)).ConfigureAwait(true);
        _saving = false;
        if (!IsInstanceValid(this))
        {
            return;
        }

        _save.Disabled = false;
        _save.Text = "Guardar";
        if (outcome.Result.IsSuccess)
        {
            ui.Toast("Etiquetas guardadas");
            ui.Navigation?.Back();
        }
        else
        {
            ui.Toast(UserMessages.For(outcome.Result.Error));
        }
    }
}
