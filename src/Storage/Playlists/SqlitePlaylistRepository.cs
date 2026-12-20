using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Utils.Text;
using MonshouNoMusic.Storage.Database;

namespace MonshouNoMusic.Storage.Playlists;

/// <summary>
/// Playlists sobre la misma base SQLite que la biblioteca (comparte el cerrojo de escritor WAL).
/// <list type="bullet">
/// <item><b>Manuales:</b> tabla <c>playlist_items(playlist_id, position, track_id)</c>. Cada mutación
/// lee el orden actual, lo modifica en memoria y lo reescribe en una única transacción, de modo que
/// las posiciones quedan siempre compactas (0..N-1) aunque se hayan borrado pistas (ON DELETE CASCADE).</item>
/// <item><b>Inteligentes:</b> reglas en <c>smart_json</c>, evaluadas al vuelo como SQL parametrizado
/// (siempre al día con la biblioteca, sin tablas materializadas que sincronizar).</item>
/// </list>
/// </summary>
public sealed class SqlitePlaylistRepository : IPlaylistRepository
{
    public const int MaxNameLength = 200;
    public const int MaxManualTracks = 100_000;

    private readonly SqliteLibraryRepository _db;
    private readonly AppEventHub? _events;

    public SqlitePlaylistRepository(SqliteLibraryRepository database, AppEventHub? events)
    {
        _db = database ?? throw new ArgumentNullException(nameof(database));
        _events = events;
    }

    /// <summary>Reloj inyectable para las reglas "en los últimos N días" (pruebas).</summary>
    public Func<DateTime> UtcNow { get; set; } = static () => DateTime.UtcNow;

    public async ValueTask<IReadOnlyList<Playlist>> GetAllAsync(CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        var list = new List<Playlist>();
        await using SqliteConnection conn = await _db.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (SqliteCommand cmd = conn.CreateCommand())
        {
            cmd.CommandText = SelectPlaylists + " ORDER BY p.name COLLATE NOCASE, p.id";
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                list.Add(ReadPlaylist(reader));
            }
        }

        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == PlaylistKind.Smart && list[i].SmartDefinition is { } def)
            {
                list[i] = await FillSmartStatsAsync(conn, list[i], def, cancellationToken).ConfigureAwait(false);
            }
        }

        return list;
    }

    public async ValueTask<Playlist?> GetAsync(PlaylistId id, CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        await using SqliteConnection conn = await _db.OpenAsync(cancellationToken).ConfigureAwait(false);
        Playlist? playlist;
        await using (SqliteCommand cmd = conn.CreateCommand())
        {
            cmd.CommandText = SelectPlaylists + " WHERE p.id = $id";
            cmd.Parameters.AddWithValue("$id", id.Value);
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            playlist = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadPlaylist(reader) : null;
        }

        if (playlist is { Kind: PlaylistKind.Smart, SmartDefinition: { } definition })
        {
            playlist = await FillSmartStatsAsync(conn, playlist, definition, cancellationToken).ConfigureAwait(false);
        }

        return playlist;
    }

    public async ValueTask<Result<Playlist>> CreateAsync(string name, PlaylistKind kind, SmartPlaylistDefinition? definition, CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        string clean = CleanName(name);
        if (clean.Length == 0)
        {
            return Result<Playlist>.Fail(ErrorCode.InvalidArgument, "name");
        }

        if (kind == PlaylistKind.Smart)
        {
            if (definition is null)
            {
                return Result<Playlist>.Fail(ErrorCode.InvalidArgument, "definition");
            }

            Result valid = SmartPlaylistQuery.Validate(definition);
            if (valid.IsFailure)
            {
                return Result<Playlist>.Fail(valid.Error, valid.Detail);
            }
        }

        DateTime now = UtcNow();
        Result<long> inserted = await _db.WriteAsync<long>(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO playlists(name, kind, smart_json, created_utc, modified_utc) VALUES ($n, $k, $j, $c, $c); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$n", clean);
            cmd.Parameters.AddWithValue("$k", (int)kind);
            cmd.Parameters.AddWithValue("$j", kind == PlaylistKind.Smart ? SmartPlaylistJson.Serialize(definition!) : DBNull.Value);
            cmd.Parameters.AddWithValue("$c", now.Ticks);
            long newId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            return Result<long>.Ok(newId);
        }, cancellationToken).ConfigureAwait(false);

        if (inserted.IsFailure)
        {
            return Result<Playlist>.Fail(inserted.Error, inserted.Detail);
        }

        var id = new PlaylistId(inserted.Value);
        Publish(id, PlaylistChangeKind.Created);
        Playlist? created = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        return created is null ? Result<Playlist>.Fail(ErrorCode.DatabaseError, "created playlist not found") : Result<Playlist>.Ok(created);
    }

    public async ValueTask<Result> RenameAsync(PlaylistId id, string newName, CancellationToken cancellationToken)
    {
        string clean = CleanName(newName);
        if (clean.Length == 0)
        {
            return Result.Fail(ErrorCode.InvalidArgument, "name");
        }

        Result r = await UpdateRowAsync(id, "name = $v", clean, cancellationToken).ConfigureAwait(false);
        if (r.IsSuccess)
        {
            Publish(id, PlaylistChangeKind.Renamed);
        }

        return r;
    }

    public async ValueTask<Result> DeleteAsync(PlaylistId id, CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        Result<int> r = await _db.WriteAsync<int>(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM playlists WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id.Value);
            int n = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return n > 0 ? Result<int>.Ok(n) : Result<int>.Fail(ErrorCode.FileNotFound, "playlist");
        }, cancellationToken).ConfigureAwait(false);
        if (r.IsSuccess)
        {
            Publish(id, PlaylistChangeKind.Deleted);
            return Result.Ok;
        }

        return Result.Fail(r.Error, r.Detail);
    }

    public async ValueTask<Result> UpdateSmartDefinitionAsync(PlaylistId id, SmartPlaylistDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Result valid = SmartPlaylistQuery.Validate(definition);
        if (valid.IsFailure)
        {
            return valid;
        }

        Result r = await UpdateRowAsync(id, "smart_json = $v", SmartPlaylistJson.Serialize(definition), cancellationToken, requireKind: PlaylistKind.Smart).ConfigureAwait(false);
        if (r.IsSuccess)
        {
            Publish(id, PlaylistChangeKind.RulesChanged);
        }

        return r;
    }

    public async ValueTask<int> CountTracksAsync(PlaylistId id, CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        await using SqliteConnection conn = await _db.OpenAsync(cancellationToken).ConfigureAwait(false);
        (PlaylistKind kind, SmartPlaylistDefinition? def) = await GetKindAsync(conn, null, id, cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        if (kind == PlaylistKind.Smart && def is not null)
        {
            var sql = new StringBuilder("SELECT COUNT(*) FROM (SELECT t.id FROM tracks t");
            SmartPlaylistQuery.AppendWhere(sql, cmd, def, UtcNow());
            SmartPlaylistQuery.AppendOrderAndLimit(sql, cmd, def);
            sql.Append(')');
            cmd.CommandText = sql.ToString();
        }
        else
        {
            cmd.CommandText = "SELECT COUNT(*) FROM playlist_items WHERE playlist_id = $id";
            cmd.Parameters.AddWithValue("$id", id.Value);
        }

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async ValueTask<int> GetTrackIdsAsync(PlaylistId id, int offset, Memory<TrackId> destination, CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        if (destination.IsEmpty)
        {
            return 0;
        }

        await using SqliteConnection conn = await _db.OpenAsync(cancellationToken).ConfigureAwait(false);
        (PlaylistKind kind, SmartPlaylistDefinition? def) = await GetKindAsync(conn, null, id, cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        if (kind == PlaylistKind.Smart && def is not null)
        {
            var sql = new StringBuilder("SELECT id FROM (SELECT t.id AS id FROM tracks t");
            SmartPlaylistQuery.AppendWhere(sql, cmd, def, UtcNow());
            SmartPlaylistQuery.AppendOrderAndLimit(sql, cmd, def);
            sql.Append(") LIMIT $n OFFSET $o");
            cmd.CommandText = sql.ToString();
        }
        else
        {
            cmd.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id = $id ORDER BY position LIMIT $n OFFSET $o";
            cmd.Parameters.AddWithValue("$id", id.Value);
        }

        cmd.Parameters.AddWithValue("$n", destination.Length);
        cmd.Parameters.AddWithValue("$o", Math.Max(0, offset));
        int count = 0;
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (count < destination.Length && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            destination.Span[count++] = new TrackId(reader.GetInt64(0));
        }

        return count;
    }

    public ValueTask<Result> AddTracksAsync(PlaylistId id, ReadOnlyMemory<TrackId> tracks, int insertIndex, CancellationToken cancellationToken)
    {
        TrackId[] toAdd = tracks.ToArray();
        return MutateAsync(id, items =>
        {
            int index = insertIndex < 0 || insertIndex > items.Count ? items.Count : insertIndex;
            var valid = new List<long>(toAdd.Length);
            foreach (TrackId t in toAdd)
            {
                if (t.IsValid)
                {
                    valid.Add(t.Value);
                }
            }

            items.InsertRange(index, valid);
            return Result.Ok;
        }, cancellationToken);
    }

    public ValueTask<Result> ReplaceTracksAsync(PlaylistId id, ReadOnlyMemory<TrackId> tracks, CancellationToken cancellationToken)
    {
        TrackId[] all = tracks.ToArray();
        return MutateAsync(id, items =>
        {
            items.Clear();
            foreach (TrackId t in all)
            {
                if (t.IsValid)
                {
                    items.Add(t.Value);
                }
            }

            return Result.Ok;
        }, cancellationToken);
    }

    public ValueTask<Result> RemoveTracksAtAsync(PlaylistId id, ReadOnlyMemory<int> positions, CancellationToken cancellationToken)
    {
        int[] remove = positions.ToArray();
        return MutateAsync(id, items =>
        {
            Array.Sort(remove);
            for (int i = remove.Length - 1; i >= 0; i--)
            {
                int p = remove[i];
                if ((i < remove.Length - 1 && remove[i + 1] == p) || p < 0 || p >= items.Count)
                {
                    continue; // duplicado o fuera de rango
                }

                items.RemoveAt(p);
            }

            return Result.Ok;
        }, cancellationToken);
    }

    public ValueTask<Result> MoveTrackAsync(PlaylistId id, int fromIndex, int toIndex, CancellationToken cancellationToken) =>
        MutateAsync(id, items =>
        {
            if (fromIndex < 0 || fromIndex >= items.Count || toIndex < 0 || toIndex >= items.Count)
            {
                return Result.Fail(ErrorCode.InvalidArgument, "index");
            }

            long track = items[fromIndex];
            items.RemoveAt(fromIndex);
            items.Insert(toIndex, track);
            return Result.Ok;
        }, cancellationToken);

    // ------------------------------------------------------------------ Internos

    private const string SelectPlaylists = """
        SELECT p.id, p.name, p.kind, p.smart_json, p.created_utc, p.modified_utc,
               (SELECT COUNT(*) FROM playlist_items i WHERE i.playlist_id = p.id),
               (SELECT IFNULL(SUM(t.duration_ms), 0) FROM playlist_items i JOIN tracks t ON t.id = i.track_id WHERE i.playlist_id = p.id),
               (SELECT t.artwork_hash FROM playlist_items i JOIN tracks t ON t.id = i.track_id
                 WHERE i.playlist_id = p.id AND t.artwork_hash <> 0 ORDER BY i.position LIMIT 1)
        FROM playlists p
        """;

    private static Playlist ReadPlaylist(SqliteDataReader r)
    {
        var kind = (PlaylistKind)r.GetInt32(2);
        SmartPlaylistDefinition? def = null;
        if (kind == PlaylistKind.Smart)
        {
            Result<SmartPlaylistDefinition> parsed = SmartPlaylistJson.Deserialize(r.IsDBNull(3) ? null : r.GetString(3));
            // Definición dañada: se muestra la playlist vacía (todas las reglas fallan) en lugar de perderla.
            def = parsed.IsSuccess ? parsed.Value : new SmartPlaylistDefinition { Rules = [new SmartPlaylistRule(TrackField.FilePath, SmartRuleOperator.Equals, "\u0000")] };
        }

        return new Playlist
        {
            Id = new PlaylistId(r.GetInt64(0)),
            Name = r.GetString(1),
            Kind = kind,
            SmartDefinition = def,
            CreatedUtc = new DateTime(r.GetInt64(4), DateTimeKind.Utc),
            ModifiedUtc = new DateTime(r.GetInt64(5), DateTimeKind.Utc),
            TrackCount = kind == PlaylistKind.Manual ? r.GetInt32(6) : 0,
            TotalDuration = kind == PlaylistKind.Manual ? TimeSpan.FromMilliseconds(r.GetInt64(7)) : TimeSpan.Zero,
            Artwork = kind == PlaylistKind.Manual && !r.IsDBNull(8) ? new ArtworkKey(unchecked((ulong)r.GetInt64(8))) : ArtworkKey.None,
        };
    }

    private async Task<Playlist> FillSmartStatsAsync(SqliteConnection conn, Playlist playlist, SmartPlaylistDefinition def, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        var sql = new StringBuilder("SELECT COUNT(*), IFNULL(SUM(d), 0), IFNULL(MAX(CASE WHEN rn = 1 THEN a END), 0) FROM (SELECT t.duration_ms AS d, t.artwork_hash AS a, ROW_NUMBER() OVER (ORDER BY " + SqliteLibraryRepository.OrderBy(def.SortBy, def.SortDirection) + ") AS rn FROM tracks t");
        SmartPlaylistQuery.AppendWhere(sql, cmd, def, UtcNow());
        SmartPlaylistQuery.AppendOrderAndLimit(sql, cmd, def);
        sql.Append(')');
        cmd.CommandText = sql.ToString();
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return playlist;
        }

        return playlist with
        {
            TrackCount = r.GetInt32(0),
            TotalDuration = TimeSpan.FromMilliseconds(r.GetInt64(1)),
            Artwork = new ArtworkKey(unchecked((ulong)r.GetInt64(2))),
        };
    }

    private static async Task<(PlaylistKind Kind, SmartPlaylistDefinition? Definition)> GetKindAsync(SqliteConnection conn, SqliteTransaction? tx, PlaylistId id, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT kind, smart_json FROM playlists WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id.Value);
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return ((PlaylistKind)255, null);
        }

        var kind = (PlaylistKind)r.GetInt32(0);
        if (kind != PlaylistKind.Smart)
        {
            return (kind, null);
        }

        Result<SmartPlaylistDefinition> def = SmartPlaylistJson.Deserialize(r.IsDBNull(1) ? null : r.GetString(1));
        return (kind, def.IsSuccess ? def.Value : new SmartPlaylistDefinition { Rules = [new SmartPlaylistRule(TrackField.FilePath, SmartRuleOperator.Equals, "\u0000")] });
    }

    private async ValueTask<Result> UpdateRowAsync(PlaylistId id, string assignment, string value, CancellationToken cancellationToken, PlaylistKind? requireKind = null)
    {
        _db.EnsureInitialized();
        long now = UtcNow().Ticks;
        Result<int> r = await _db.WriteAsync<int>(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE playlists SET " + assignment + ", modified_utc = $m WHERE id = $id" + (requireKind.HasValue ? " AND kind = $k" : string.Empty);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.Parameters.AddWithValue("$m", now);
            cmd.Parameters.AddWithValue("$id", id.Value);
            if (requireKind.HasValue)
            {
                cmd.Parameters.AddWithValue("$k", (int)requireKind.Value);
            }

            int n = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return n > 0 ? Result<int>.Ok(n) : Result<int>.Fail(ErrorCode.FileNotFound, "playlist");
        }, cancellationToken).ConfigureAwait(false);
        return r.IsSuccess ? Result.Ok : Result.Fail(r.Error, r.Detail);
    }

    /// <summary>Lee el orden actual, aplica <paramref name="mutation"/> y reescribe todo en una transacción.</summary>
    private async ValueTask<Result> MutateAsync(PlaylistId id, Func<List<long>, Result> mutation, CancellationToken cancellationToken)
    {
        _db.EnsureInitialized();
        long now = UtcNow().Ticks;
        Result<int> r = await _db.WriteAsync<int>(async (conn, tx, ct) =>
        {
            (PlaylistKind kind, _) = await GetKindAsync(conn, tx, id, ct).ConfigureAwait(false);
            if (kind != PlaylistKind.Manual)
            {
                return Result<int>.Fail(kind == PlaylistKind.Smart ? ErrorCode.NotSupported : ErrorCode.FileNotFound, "manual playlist required");
            }

            var items = new List<long>();
            await using (SqliteCommand read = conn.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id = $id ORDER BY position";
                read.Parameters.AddWithValue("$id", id.Value);
                await using SqliteDataReader reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    items.Add(reader.GetInt64(0));
                }
            }

            Result applied = mutation(items);
            if (applied.IsFailure)
            {
                return Result<int>.Fail(applied.Error, applied.Detail);
            }

            if (items.Count > MaxManualTracks)
            {
                return Result<int>.Fail(ErrorCode.InvalidArgument, "playlist too large");
            }

            await using (SqliteCommand clear = conn.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM playlist_items WHERE playlist_id = $id";
                clear.Parameters.AddWithValue("$id", id.Value);
                await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            int position = 0;
            await using (SqliteCommand insert = conn.CreateCommand())
            {
                insert.Transaction = tx;
                // Solo inserta si la pista existe (ids obsoletos se descartan sin romper la FK).
                insert.CommandText = "INSERT INTO playlist_items(playlist_id, position, track_id) SELECT $id, $pos, id FROM tracks WHERE id = $track";
                SqliteParameter pId = insert.Parameters.Add("$id", SqliteType.Integer);
                SqliteParameter pPos = insert.Parameters.Add("$pos", SqliteType.Integer);
                SqliteParameter pTrack = insert.Parameters.Add("$track", SqliteType.Integer);
                pId.Value = id.Value;
                await insert.PrepareAsync(ct).ConfigureAwait(false);
                foreach (long track in items)
                {
                    pPos.Value = position;
                    pTrack.Value = track;
                    position += await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await using (SqliteCommand touch = conn.CreateCommand())
            {
                touch.Transaction = tx;
                touch.CommandText = "UPDATE playlists SET modified_utc = $m WHERE id = $id";
                touch.Parameters.AddWithValue("$m", now);
                touch.Parameters.AddWithValue("$id", id.Value);
                await touch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return Result<int>.Ok(position);
        }, cancellationToken).ConfigureAwait(false);

        if (r.IsSuccess)
        {
            Publish(id, PlaylistChangeKind.ContentChanged);
            return Result.Ok;
        }

        return Result.Fail(r.Error, r.Detail);
    }

    private static string CleanName(string? name)
    {
        string clean = TextSanitizer.Clean(name, MaxNameLength, multiline: false);
        return clean;
    }

    private void Publish(PlaylistId id, PlaylistChangeKind kind) =>
        _events?.DeferredPlaylistChanged.Enqueue(new PlaylistChangedEvent(id, kind));
}
