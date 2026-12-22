using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.UI.Controls;
using MonshouNoMusic.UI.Navigation;
using MonshouNoMusic.UI.Shell;
using MonshouNoMusic.UI.Theming;

namespace MonshouNoMusic.UI.Views;

/// <summary>
/// Editor de playlists inteligentes: nombre, "cumplir todas / cualquiera", reglas (campo, operador,
/// valor), orden y límite. Las reglas se validan y se compilan a SQL parametrizado en la capa Storage
/// (Fase 3); aquí solo se construye el <see cref="SmartPlaylistDefinition"/>.
/// </summary>
public sealed partial class SmartPlaylistEditorView : PageView
{
    private static readonly (string Label, TrackField Field)[] Fields =
    [
        ("Título", TrackField.Title), ("Artista", TrackField.Artist), ("Artista del álbum", TrackField.AlbumArtist),
        ("Álbum", TrackField.Album), ("Género", TrackField.Genre), ("Año", TrackField.Year),
        ("Duración (s)", TrackField.Duration), ("Añadida", TrackField.DateAdded), ("Última reproducción", TrackField.LastPlayed),
        ("Reproducciones", TrackField.PlayCount), ("Valoración", TrackField.Rating), ("Ruta", TrackField.FilePath),
        ("Formato", TrackField.Format), ("Bitrate (kbps)", TrackField.BitrateKbps), ("Frecuencia (Hz)", TrackField.SampleRate),
    ];

    private static readonly (string Label, SmartRuleOperator Op)[] Operators =
    [
        ("es", SmartRuleOperator.Equals), ("no es", SmartRuleOperator.NotEquals), ("contiene", SmartRuleOperator.Contains),
        ("no contiene", SmartRuleOperator.NotContains), ("empieza por", SmartRuleOperator.StartsWith),
        ("mayor que", SmartRuleOperator.GreaterThan), ("menor que", SmartRuleOperator.LessThan),
        ("en los últimos (días)", SmartRuleOperator.InLastDays),
    ];

    /// <summary>Plantillas listas para usar (1.0.6): nombre, reglas, orden y límite.</summary>
    private static readonly (string Name, SmartPlaylistRule Rule, TrackField Sort, bool Descending, int Limit)[] Templates =
    [
        ("Añadidas recientemente", new SmartPlaylistRule(TrackField.DateAdded, SmartRuleOperator.InLastDays, "30"), TrackField.DateAdded, true, 100),
        ("Más escuchadas", new SmartPlaylistRule(TrackField.PlayCount, SmartRuleOperator.GreaterThan, "0"), TrackField.PlayCount, true, 50),
        ("Escuchadas esta semana", new SmartPlaylistRule(TrackField.LastPlayed, SmartRuleOperator.InLastDays, "7"), TrackField.LastPlayed, true, 0),
        ("Nunca escuchadas", new SmartPlaylistRule(TrackField.PlayCount, SmartRuleOperator.Equals, "0"), TrackField.DateAdded, true, 0),
        ("Alta calidad (FLAC)", new SmartPlaylistRule(TrackField.Format, SmartRuleOperator.Equals, "FLAC"), TrackField.Artist, false, 0),
    ];

    private readonly Playlist? _existing;
    private readonly LineEdit _name = new() { PlaceholderText = "Nombre de la playlist", CustomMinimumSize = new Vector2(0, 48) };
    private readonly OptionButton _match = new();
    private readonly OptionButton _sort = new();
    private readonly OptionButton _direction = new();
    private readonly SpinBox _limit = new() { MinValue = 0, MaxValue = 100000, Step = 1, CustomMinimumSize = new Vector2(120, 48) };
    private readonly VBoxContainer _rules = new();
    private readonly List<(OptionButton Field, OptionButton Op, LineEdit Value, Control Row)> _ruleRows = [];

    public SmartPlaylistEditorView(Playlist? existing)
    {
        _existing = existing;
    }

    public override string Title => _existing is null ? "Nueva playlist inteligente" : "Editar reglas";

    protected override void OnDispose() => NodeLifetime.FreeDetached(_name, _match, _sort, _direction, _limit, _rules);

    protected override void Build()
    {
        VBoxContainer content = UiFactory.VBox(12);
        content.AddChild(UiFactory.Paragraph(
            "Una playlist inteligente se llena sola: eliges unas reglas (por ejemplo, «añadidas en los últimos 30 días» o «más de 5 reproducciones») y siempre muestra las canciones de tu biblioteca que las cumplen, también las que añadas después.",
            ThemeNames.CaptionLabel));
        if (_existing is null)
        {
            content.AddChild(UiFactory.Label("Empieza con una plantilla", ThemeNames.SubtitleLabel));
            HFlowContainer templates = UiFactory.Flow(8);
            foreach (var t in Templates)
            {
                var template = t;
                templates.AddChild(UiFactory.Chip(template.Name, false, _ => ApplyTemplate(template.Name, template.Rule, template.Sort, template.Descending, template.Limit)));
            }

            content.AddChild(templates);
        }

        content.AddChild(_name);
        _match.AddItem("Cumplir todas las reglas");
        _match.AddItem("Cumplir cualquier regla");
        _match.CustomMinimumSize = new Vector2(0, 48);
        Compact(_match);
        content.AddChild(_match);
        content.AddChild(UiFactory.Label("Reglas", ThemeNames.TitleLabel));
        content.AddChild(_rules);
        content.AddChild(UiFactory.Button("Añadir regla", () => AddRule(null)));
        content.AddChild(UiFactory.Separator());
        foreach ((string label, _) in Fields)
        {
            _sort.AddItem(label);
        }

        _direction.AddItem("Ascendente");
        _direction.AddItem("Descendente");
        _sort.CustomMinimumSize = new Vector2(0, 48);
        _direction.CustomMinimumSize = new Vector2(0, 48);
        _sort.CustomMinimumSize = new Vector2(200, 48);
        _direction.CustomMinimumSize = new Vector2(150, 48);
        Compact(_sort);
        Compact(_direction);

        // Etiqueta encima y los dos desplegables a lo ancho: en una fila con el texto no cabían en vertical.
        content.AddChild(UiFactory.VBox(6, UiFactory.Paragraph("Ordenar por"), Flow(_sort, _direction)));
        content.AddChild(UiFactory.SettingRow("Límite de canciones", "0 = sin límite", _limit));
        content.AddChild(UiFactory.HBox(8, UiFactory.Spacer(),
            UiFactory.Button("Cancelar", () => Ui?.Navigation?.Back(), ThemeNames.FlatButton),
            UiFactory.Button("Guardar", () => _ = SaveAsync(), ThemeNames.AccentButton)));

        ScrollContainer scroll = UiFactory.Scroll(UiFactory.Margin(content, 16));
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // Solo desplazamiento vertical: el contenido se ajusta al ancho de la pantalla en vez de salirse.
        scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
        AddChild(scroll);

        if (_existing?.SmartDefinition is { } def)
        {
            _name.Text = _existing.Name;
            _match.Selected = def.MatchMode == SmartMatchMode.Any ? 1 : 0;
            _sort.Selected = Math.Max(0, Array.FindIndex(Fields, f => f.Field == def.SortBy));
            _direction.Selected = def.SortDirection == SortDirection.Descending ? 1 : 0;
            _limit.Value = def.Limit;
            foreach (SmartPlaylistRule rule in def.Rules)
            {
                AddRule(rule);
            }
        }
        else
        {
            // Por defecto, una regla que cumple una biblioteca recién escaneada (antes «más de 5
            // reproducciones», que al principio no daba ninguna canción y parecía que no hacía nada).
            var first = Templates[0];
            ApplyTemplate(first.Name, first.Rule, first.Sort, first.Descending, first.Limit);
        }
    }

    private void ApplyTemplate(string name, SmartPlaylistRule rule, TrackField sort, bool descending, int limit)
    {
        foreach (var r in _ruleRows)
        {
            r.Row.QueueFree();
        }

        _ruleRows.Clear();
        _name.Text = name;
        _match.Selected = 0;
        _sort.Selected = Math.Max(0, Array.FindIndex(Fields, f => f.Field == sort));
        _direction.Selected = descending ? 1 : 0;
        _limit.Value = limit;
        AddRule(rule);
    }

    private void AddRule(SmartPlaylistRule? rule)
    {
        var field = new OptionButton { CustomMinimumSize = new Vector2(0, 48) };
        Compact(field);
        foreach ((string label, _) in Fields)
        {
            field.AddItem(label);
        }

        var op = new OptionButton { CustomMinimumSize = new Vector2(0, 48) };
        Compact(op);
        foreach ((string label, _) in Operators)
        {
            op.AddItem(label);
        }

        var value = new LineEdit { PlaceholderText = "Valor", CustomMinimumSize = new Vector2(0, 48), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        if (rule is not null)
        {
            field.Selected = Math.Max(0, Array.FindIndex(Fields, f => f.Field == rule.Field));
            op.Selected = Math.Max(0, Array.FindIndex(Operators, o => o.Op == rule.Operator));
            value.Text = rule.Value;
        }

        field.CustomMinimumSize = new Vector2(150, 48);
        op.CustomMinimumSize = new Vector2(210, 48);
        HFlowContainer top = Flow(field, op);
        HBoxContainer bottom = UiFactory.HBox(8, value);
        PanelContainer card = UiFactory.Panel(UiFactory.VBox(6, top, bottom), ThemeNames.CardPanel);
        IconButton remove = UiFactory.Icon(IconKind.Close, "Quitar regla", () => RemoveRule(card));
        bottom.AddChild(remove);
        _rules.AddChild(card); // (antes se añadía también a un contenedor huérfano y la tarjeta no aparecía)
        _ruleRows.Add((field, op, value, card));
    }

    /// <summary>
    /// Un desplegable mide por defecto lo que su opción más larga («Última reproducción», «en los últimos
    /// (días)»): dos en una fila pasaban de 500 dp y en un teléfono en vertical la página quedaba cortada por
    /// la derecha. Ahora reparten el ancho disponible y recortan el texto con puntos suspensivos.
    /// </summary>
    private static void Compact(OptionButton button)
    {
        button.FitToLongestItem = false;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    /// <summary>Dos controles en una fila si caben; si no (teléfono en vertical), uno debajo del otro.</summary>
    private static HFlowContainer Flow(Control first, Control second)
    {
        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 8);
        flow.AddThemeConstantOverride("v_separation", 8);
        flow.AddChild(first);
        flow.AddChild(second);
        return flow;
    }

    private void RemoveRule(Control card)
    {
        int index = _ruleRows.FindIndex(r => r.Row == card);
        if (index >= 0)
        {
            _ruleRows.RemoveAt(index);
        }

        card.QueueFree();
    }

    private SmartPlaylistDefinition BuildDefinition()
    {
        var rules = new List<SmartPlaylistRule>(_ruleRows.Count);
        foreach ((OptionButton field, OptionButton op, LineEdit value, _) in _ruleRows)
        {
            string text = value.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            rules.Add(new SmartPlaylistRule(Fields[Math.Max(0, field.Selected)].Field, Operators[Math.Max(0, op.Selected)].Op, text));
        }

        return new SmartPlaylistDefinition
        {
            MatchMode = _match.Selected == 1 ? SmartMatchMode.Any : SmartMatchMode.All,
            Rules = rules,
            SortBy = Fields[Math.Max(0, _sort.Selected)].Field,
            SortDirection = _direction.Selected == 1 ? SortDirection.Descending : SortDirection.Ascending,
            Limit = (int)_limit.Value,
        };
    }

    private async Task SaveAsync()
    {
        UiContext? ui = Ui;
        if (ui?.Playlists is null)
        {
            return;
        }

        string name = _name.Text.Trim();
        if (name.Length == 0)
        {
            ui.Toast("Escribe un nombre");
            return;
        }

        SmartPlaylistDefinition definition = BuildDefinition();
        if (definition.Rules.Count == 0)
        {
            ui.Toast("Añade al menos una regla con valor");
            return;
        }

        Result result;
        Playlist? open = null;
        if (_existing is null)
        {
            Result<Playlist> created = await Task.Run(async () => await ui.Playlists.CreateAsync(name, PlaylistKind.Smart, definition, default).ConfigureAwait(false)).ConfigureAwait(true);
            result = created.AsResult();
            open = created.IsSuccess ? created.Value : null;
        }
        else
        {
            result = await Task.Run(async () =>
            {
                Result r = await ui.Playlists.UpdateSmartDefinitionAsync(_existing.Id, definition, default).ConfigureAwait(false);
                if (r.IsSuccess && name != _existing.Name)
                {
                    r = await ui.Playlists.RenameAsync(_existing.Id, name, default).ConfigureAwait(false);
                }

                return r;
            }).ConfigureAwait(true);
        }

        if (result.IsSuccess)
        {
            ui.Toast(string.Create(CultureInfo.CurrentCulture, $"Playlist «{name}» guardada"));
            ui.Navigation?.Back();
            if (open is not null)
            {
                // Se abre en el acto para ver qué canciones cumplen las reglas.
                ui.Navigation?.Push(new TrackListPage(open));
            }
        }
        else
        {
            ui.Toast(string.Concat(UserMessages.For(result.Error), result.Detail is null ? string.Empty : string.Concat(": ", result.Detail)));
        }
    }
}
