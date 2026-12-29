using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Storage.Database;

namespace MonshouNoMusic.Storage.Playlists;

/// <summary>
/// Traduce una <see cref="SmartPlaylistDefinition"/> a SQL <b>parametrizado</b>: columnas y operadores
/// provienen de listas blancas y los valores del usuario viajan siempre como parámetros, por lo que
/// las reglas no pueden inyectar SQL. Valida tipos (texto / número / fecha) antes de ejecutar.
/// </summary>
public static class SmartPlaylistQuery
{
    public const int MaxRules = 32;
    public const int MaxValueLength = 512;

    private enum FieldType : byte
    {
        Text,
        Number,
        Date,
        Seconds,
        Format,
    }

    public static Result Validate(SmartPlaylistDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Rules.Count > MaxRules)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "too many rules");
        }

        if (definition.Limit < 0)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "limit");
        }

        for (int i = 0; i < definition.Rules.Count; i++)
        {
            SmartPlaylistRule rule = definition.Rules[i];
            if (!TryGetField(rule.Field, out _, out FieldType type))
            {
                return Result.Fail(ErrorCode.InvalidArgument, "field " + rule.Field);
            }

            if ((rule.Value ?? string.Empty).Length > MaxValueLength)
            {
                return Result.Fail(ErrorCode.InvalidArgument, "value too long");
            }

            if (!IsOperatorAllowed(type, rule.Operator) || !TryConvert(type, rule.Operator, rule.Value ?? string.Empty, out _))
            {
                return Result.Fail(ErrorCode.InvalidArgument, $"rule {i + 1}: {rule.Field} {rule.Operator} '{rule.Value}'");
            }
        }

        return Result.Ok;
    }

    /// <summary>Añade <c>WHERE ...</c> (sin reglas: todas las pistas) usando alias <c>t</c> para <c>tracks</c>.</summary>
    internal static void AppendWhere(StringBuilder sql, SqliteCommand cmd, SmartPlaylistDefinition definition, DateTime utcNow)
    {
        if (definition.Rules.Count == 0)
        {
            return;
        }

        string joiner = definition.MatchMode == SmartMatchMode.Any ? " OR " : " AND ";
        sql.Append(" WHERE (");
        for (int i = 0; i < definition.Rules.Count; i++)
        {
            SmartPlaylistRule rule = definition.Rules[i];
            if (!TryGetField(rule.Field, out string column, out FieldType type) ||
                !IsOperatorAllowed(type, rule.Operator) ||
                !TryConvert(type, rule.Operator, rule.Value ?? string.Empty, out object value))
            {
                throw new InvalidOperationException("Smart playlist definition not validated.");
            }

            if (i > 0)
            {
                sql.Append(joiner);
            }

            string p = "$r" + i.ToString(CultureInfo.InvariantCulture);
            switch (rule.Operator)
            {
                case SmartRuleOperator.Equals:
                    sql.Append(column).Append(type == FieldType.Text ? " = " + p + " COLLATE NOCASE" : " = " + p);
                    break;
                case SmartRuleOperator.NotEquals:
                    sql.Append(column).Append(type == FieldType.Text ? " <> " + p + " COLLATE NOCASE" : " <> " + p);
                    break;
                case SmartRuleOperator.Contains:
                    sql.Append(column).Append(" LIKE ").Append(p).Append(" ESCAPE '!'");
                    value = "%" + EscapeLike((string)value) + "%";
                    break;
                case SmartRuleOperator.NotContains:
                    sql.Append(column).Append(" NOT LIKE ").Append(p).Append(" ESCAPE '!'");
                    value = "%" + EscapeLike((string)value) + "%";
                    break;
                case SmartRuleOperator.StartsWith:
                    sql.Append(column).Append(" LIKE ").Append(p).Append(" ESCAPE '!'");
                    value = EscapeLike((string)value) + "%";
                    break;
                case SmartRuleOperator.GreaterThan:
                    sql.Append(column).Append(" > ").Append(p);
                    break;
                case SmartRuleOperator.LessThan:
                    sql.Append(column).Append(" < ").Append(p);
                    break;
                case SmartRuleOperator.InLastDays:
                    sql.Append(column).Append(" >= ").Append(p);
                    value = utcNow.AddDays(-(double)(long)value).Ticks;
                    break;
                default:
                    throw new InvalidOperationException("operator");
            }

            cmd.Parameters.AddWithValue(p, value);
        }

        sql.Append(')');
    }

    internal static void AppendOrderAndLimit(StringBuilder sql, SqliteCommand cmd, SmartPlaylistDefinition definition)
    {
        sql.Append(" ORDER BY ").Append(SqliteLibraryRepository.OrderBy(definition.SortBy, definition.SortDirection));
        if (definition.Limit > 0)
        {
            sql.Append(" LIMIT $smartLimit");
            cmd.Parameters.AddWithValue("$smartLimit", definition.Limit);
        }
    }

    private static bool TryGetField(TrackField field, out string column, out FieldType type)
    {
        (column, type) = field switch
        {
            TrackField.Title => ("t.title", FieldType.Text),
            TrackField.Artist => ("t.artist", FieldType.Text),
            TrackField.AlbumArtist => ("t.album_artist", FieldType.Text),
            TrackField.Album => ("t.album", FieldType.Text),
            TrackField.Genre => ("t.genre", FieldType.Text),
            TrackField.FilePath => ("t.path", FieldType.Text),
            TrackField.Year => ("t.year", FieldType.Number),
            TrackField.TrackNumber => ("t.track_no", FieldType.Number),
            TrackField.DiscNumber => ("t.disc_no", FieldType.Number),
            TrackField.PlayCount => ("t.play_count", FieldType.Number),
            TrackField.Rating => ("t.rating", FieldType.Number),
            TrackField.BitrateKbps => ("t.bitrate", FieldType.Number),
            TrackField.SampleRate => ("t.sample_rate", FieldType.Number),
            TrackField.Duration => ("t.duration_ms", FieldType.Seconds),
            TrackField.DateAdded => ("t.date_added", FieldType.Date),
            TrackField.LastPlayed => ("IFNULL(t.last_played, 0)", FieldType.Date),
            TrackField.Format => ("t.format", FieldType.Format),
            _ => (string.Empty, FieldType.Text),
        };
        return column.Length > 0;
    }

    private static bool IsOperatorAllowed(FieldType type, SmartRuleOperator op) => type switch
    {
        FieldType.Text => op is SmartRuleOperator.Equals or SmartRuleOperator.NotEquals or SmartRuleOperator.Contains or SmartRuleOperator.NotContains or SmartRuleOperator.StartsWith,
        FieldType.Number or FieldType.Seconds => op is SmartRuleOperator.Equals or SmartRuleOperator.NotEquals or SmartRuleOperator.GreaterThan or SmartRuleOperator.LessThan,
        FieldType.Date => op is SmartRuleOperator.InLastDays or SmartRuleOperator.GreaterThan or SmartRuleOperator.LessThan,
        FieldType.Format => op is SmartRuleOperator.Equals or SmartRuleOperator.NotEquals,
        _ => false,
    };

    private static bool TryConvert(FieldType type, SmartRuleOperator op, string raw, out object value)
    {
        string s = raw.Trim();
        value = s;
        switch (type)
        {
            case FieldType.Text:
                return true;
            case FieldType.Number:
                if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                {
                    value = n;
                    return true;
                }

                return false;
            case FieldType.Seconds:
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double secs) && secs >= 0 && secs < 1e7)
                {
                    value = (long)(secs * 1000);
                    return true;
                }

                return false;
            case FieldType.Date:
                if (op == SmartRuleOperator.InLastDays)
                {
                    if (long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out long days) && days is > 0 and <= 36500)
                    {
                        value = days;
                        return true;
                    }

                    return false;
                }

                if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime date))
                {
                    value = date.Ticks;
                    return true;
                }

                return false;
            case FieldType.Format:
                if (Enum.TryParse(s, ignoreCase: true, out AudioFormat format) && Enum.IsDefined(format) && format != AudioFormat.Unknown)
                {
                    value = (long)format;
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static string EscapeLike(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        foreach (char c in value)
        {
            if (c is '%' or '_' or '!')
            {
                sb.Append('!');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}

/// <summary>Serialización JSON de reglas (columna <c>smart_json</c>) sin reflexión (compatible con trimming/AOT).</summary>
public static class SmartPlaylistJson
{
    public static string Serialize(SmartPlaylistDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        using var ms = new MemoryStream(256);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("match", definition.MatchMode.ToString());
            w.WriteString("sortBy", definition.SortBy.ToString());
            w.WriteString("sortDirection", definition.SortDirection.ToString());
            w.WriteNumber("limit", definition.Limit);
            w.WriteStartArray("rules");
            foreach (SmartPlaylistRule rule in definition.Rules)
            {
                w.WriteStartObject();
                w.WriteString("field", rule.Field.ToString());
                w.WriteString("op", rule.Operator.ToString());
                w.WriteString("value", rule.Value ?? string.Empty);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    /// <summary>Lee una definición; JSON dañado o valores desconocidos devuelven <see cref="ErrorCode.CorruptFile"/>.</summary>
    public static Result<SmartPlaylistDefinition> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result<SmartPlaylistDefinition>.Fail(ErrorCode.CorruptFile, "empty");
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = doc.RootElement;
            var rules = new List<SmartPlaylistRule>();
            if (root.TryGetProperty("rules", out JsonElement array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement r in array.EnumerateArray())
                {
                    if (rules.Count >= SmartPlaylistQuery.MaxRules)
                    {
                        break;
                    }

                    if (!Enum.TryParse(r.GetProperty("field").GetString(), out TrackField field) || !Enum.IsDefined(field) ||
                        !Enum.TryParse(r.GetProperty("op").GetString(), out SmartRuleOperator op) || !Enum.IsDefined(op))
                    {
                        return Result<SmartPlaylistDefinition>.Fail(ErrorCode.CorruptFile, "rule");
                    }

                    rules.Add(new SmartPlaylistRule(field, op, r.TryGetProperty("value", out JsonElement v) ? v.GetString() ?? string.Empty : string.Empty));
                }
            }

            var definition = new SmartPlaylistDefinition
            {
                MatchMode = Enum.TryParse(Str(root, "match"), out SmartMatchMode match) && Enum.IsDefined(match) ? match : SmartMatchMode.All,
                SortBy = Enum.TryParse(Str(root, "sortBy"), out TrackField sort) && Enum.IsDefined(sort) ? sort : TrackField.Title,
                SortDirection = Enum.TryParse(Str(root, "sortDirection"), out SortDirection dir) && Enum.IsDefined(dir) ? dir : SortDirection.Ascending,
                Limit = root.TryGetProperty("limit", out JsonElement l) && l.TryGetInt32(out int limit) ? Math.Max(0, limit) : 0,
                Rules = rules,
            };
            return Result<SmartPlaylistDefinition>.Ok(definition);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Result<SmartPlaylistDefinition>.Fail(ErrorCode.CorruptFile, ex.Message);
        }
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
}
