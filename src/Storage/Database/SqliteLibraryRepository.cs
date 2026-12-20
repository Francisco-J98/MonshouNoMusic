using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Storage.Database;

/// <summary>
/// Repositorio de biblioteca sobre SQLite (Microsoft.Data.Sqlite) en modo WAL:
/// lecturas concurrentes con un único escritor serializado (sin <c>SQLITE_BUSY</c>), escrituras por
/// lotes en transacción, consultas paginadas que devuelven solo ids (la lista virtualizada
/// materializa únicamente las filas visibles) y búsqueda FTS5 por prefijo sin diacríticos.
/// Todas las consultas son parametrizadas; los campos de orden provienen de una lista blanca.
/// </summary>
public sealed class SqliteLibraryRepository : ILibraryRepository
{
    private const int MaxIdsPerStatement = 500;

    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private bool _initialized;

    public SqliteLibraryRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string DatabasePath { get; }

    public async ValueTask<Result> InitializeAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? dir = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
            string mode = (string)(await ScalarAsync(conn, "PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false) ?? "");
            if (!mode.Equals("wal", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Log(LogLevel.Warning, LogCategory.Database, $"SQLite no aceptó WAL (modo={mode}); se continúa.");
            }

            string integrity = (string)(await ScalarAsync(conn, "PRAGMA quick_check;", cancellationToken).ConfigureAwait(false) ?? "");
            if (!integrity.Equals("ok", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Log(LogLevel.Error, LogCategory.Database, $"Integridad SQLite: {integrity}");
                return Result.Fail(ErrorCode.DatabaseCorrupt, integrity);
            }

            long version = (long)(await ScalarAsync(conn, "PRAGMA user_version;", cancellationToken).ConfigureAwait(false) ?? 0L);
            if (version < LibrarySchema.CurrentVersion)
            {
                await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await ExecAsync(conn, tx, LibrarySchema.V1, cancellationToken).ConfigureAwait(false);
                await ExecAsync(conn, tx, "PRAGMA user_version=" + LibrarySchema.CurrentVersion.ToString(CultureInfo.InvariantCulture) + ";", cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                Logger.Log(LogLevel.Info, LogCategory.Database, $"Esquema migrado de v{version} a v{LibrarySchema.CurrentVersion}");
            }
            else if (version > LibrarySchema.CurrentVersion)
            {
                return Result.Fail(ErrorCode.MigrationFailed, "La base de datos es de una versión más nueva de la app.");
            }

            _initialized = true;
            return Result.Ok;
        }
        catch (SqliteException ex)
        {
            Logger.Exception(LogCategory.Database, ex, "Inicialización SQLite");
            return Result.Fail(ex.SqliteErrorCode is 11 or 26 ? ErrorCode.DatabaseCorrupt : ErrorCode.DatabaseError, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Típicamente DllNotFoundException / TypeInitializationException si no se pudo cargar SQLite nativo.
            Logger.Exception(LogCategory.Database, ex, "Inicialización SQLite (biblioteca nativa)");
            Exception root = ex;
            while (root.InnerException is not null)
            {
                root = root.InnerException;
            }

            return Result.Fail(ErrorCode.DatabaseError, root.GetType().Name + ": " + root.Message);
        }
    }

    /// <summary>La base de datos se abrió y migró correctamente.</summary>
    public bool IsInitialized => _initialized;

    public async ValueTask<int> CountTracksAsync(TrackQuery query, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        var sql = new StringBuilder("SELECT COUNT(*) FROM tracks t");
        AppendWhere(sql, cmd, query);
        cmd.CommandText = sql.ToString();
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async ValueTask<int> QueryTrackIdsAsync(TrackQuery query, int offset, Memory<TrackId> destination, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        if (destination.IsEmpty)
        {
            return 0;
        }

        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        var sql = new StringBuilder("SELECT t.id FROM tracks t");
        AppendWhere(sql, cmd, query);
        sql.Append(" ORDER BY ").Append(OrderBy(query.SortBy, query.Direction));
        sql.Append(" LIMIT $limit OFFSET $offset");
        cmd.Parameters.AddWithValue("$limit", destination.Length);
        cmd.Parameters.AddWithValue("$offset", Math.Max(0, offset));
        cmd.CommandText = sql.ToString();

        int count = 0;
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (count < destination.Length && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            destination.Span[count++] = new TrackId(reader.GetInt64(0));
        }

        return count;
    }

    public async ValueTask<Track?> GetTrackAsync(TrackId id, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = TrackColumns.Select + " WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id.Value);
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? TrackColumns.Read(reader) : null;
    }

    public async ValueTask<int> GetTracksAsync(ReadOnlyMemory<TrackId> ids, Memory<Track?> destination, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        int total = Math.Min(ids.Length, destination.Length);
        if (total == 0)
        {
            return 0;
        }

        var byId = new Dictionary<long, Track>(total);
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        for (int start = 0; start < total; start += MaxIdsPerStatement)
        {
            int n = Math.Min(MaxIdsPerStatement, total - start);
            await using SqliteCommand cmd = conn.CreateCommand();
            var sql = new StringBuilder(TrackColumns.Select).Append(" WHERE id IN (");
            for (int i = 0; i < n; i++)
            {
                string p = "$i" + i.ToString(CultureInfo.InvariantCulture);
                sql.Append(i == 0 ? p : "," + p);
                cmd.Parameters.AddWithValue(p, ids.Span[start + i].Value);
            }

            cmd.CommandText = sql.Append(')').ToString();
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Track t = TrackColumns.Read(reader);
                byId[t.Id.Value] = t;
            }
        }

        for (int i = 0; i < total; i++)
        {
            destination.Span[i] = byId.GetValueOrDefault(ids.Span[i].Value);
        }

        return total;
    }

    public async ValueTask<Track?> FindByPathAsync(string filePath, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = TrackColumns.Select + " WHERE path = $path";
        cmd.Parameters.AddWithValue("$path", filePath);
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? TrackColumns.Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<Track>> FindByFileNameAsync(string fileName, int limit, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        if (string.IsNullOrWhiteSpace(fileName) || limit <= 0)
        {
            return [];
        }

        string escaped = EscapeLike(fileName.Trim());
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        // LIKE de SQLite no distingue mayúsculas en ASCII; se ancla al separador para no casar sufijos.
        cmd.CommandText = TrackColumns.Select + " WHERE path LIKE $a ESCAPE '!' OR path LIKE $b ESCAPE '!' LIMIT $limit";
        cmd.Parameters.AddWithValue("$a", "%/" + escaped);
        cmd.Parameters.AddWithValue("$b", "%\\" + escaped);
        cmd.Parameters.AddWithValue("$limit", limit);
        var list = new List<Track>();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(TrackColumns.Read(reader));
        }

        return list;
    }

    public async ValueTask<IReadOnlyList<LibraryGroup>> GetGroupsAsync(LibraryGroupKind kind, string? searchText, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        string key;
        string where;
        string artistExpr;
        switch (kind)
        {
            case LibraryGroupKind.Album:
                key = "t.album";
                artistExpr = "CASE WHEN t.album_artist <> '' THEN t.album_artist ELSE t.artist END";
                where = "t.album <> ''";
                break;
            case LibraryGroupKind.Artist:
                key = "t.artist";
                artistExpr = "''";
                where = "t.artist <> ''";
                break;
            default:
                key = "t.genre";
                artistExpr = "''";
                where = "t.genre <> ''";
                break;
        }

        // SQLite: con un único agregado MAX(), las columnas "desnudas" (t.id) proceden de la fila del
        // máximo ⇒ la pista devuelta es la dueña de la carátula elegida.
        var sql = new StringBuilder(512);
        sql.Append("SELECT ").Append(key).Append(" AS name, ")
           .Append(artistExpr).Append(" AS artist, ")
           .Append("COUNT(*), SUM(t.duration_ms), MAX(t.artwork_hash), t.id FROM tracks t WHERE ").Append(where);
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        string? match = BuildFtsMatch(searchText);
        if (match is not null)
        {
            sql.Append(" AND t.id IN (SELECT rowid FROM tracks_fts WHERE tracks_fts MATCH $match)");
            cmd.Parameters.AddWithValue("$match", match);
        }

        sql.Append(" GROUP BY ").Append(key).Append(" COLLATE NOCASE");
        if (kind == LibraryGroupKind.Album)
        {
            sql.Append(", ").Append(artistExpr).Append(" COLLATE NOCASE");
        }

        sql.Append(" ORDER BY ").Append(key).Append(" COLLATE NOCASE");
        cmd.CommandText = sql.ToString();

        var groups = new List<LibraryGroup>(256);
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            long artwork = reader.IsDBNull(4) ? 0 : reader.GetInt64(4);
            groups.Add(new LibraryGroup(
                kind,
                reader.GetString(0),
                reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                reader.GetInt32(2),
                TimeSpan.FromMilliseconds(reader.IsDBNull(3) ? 0 : reader.GetInt64(3)),
                new ArtworkKey(unchecked((ulong)artwork)),
                new TrackId(reader.GetInt64(5))));
        }

        return groups;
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

    public async ValueTask<IReadOnlyDictionary<string, FileSignature>> GetFileSignaturesAsync(CancellationToken cancellationToken)
    {
        EnsureInitialized();
        var map = new Dictionary<string, FileSignature>(StringComparer.Ordinal);
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, path, file_size, file_mtime, IFNULL(folder_id, 0) FROM tracks";
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            map[reader.GetString(1)] = new FileSignature(new TrackId(reader.GetInt64(0)), reader.GetInt64(2), reader.GetInt64(3), new LibraryFolderId(reader.GetInt64(4)));
        }

        return map;
    }

    public async ValueTask<Result> UpsertTracksAsync(IReadOnlyList<Track> tracks, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        if (tracks.Count == 0)
        {
            return Result.Ok;
        }

        return await WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = TrackColumns.Upsert;
            TrackColumns.CreateParameters(cmd);
            cmd.Prepare();
            foreach (Track t in tracks)
            {
                TrackColumns.Bind(cmd, t);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<Result> UpdateLocationAsync(TrackId id, StorageLocation newLocation, CancellationToken cancellationToken) =>
        WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE tracks SET path=$path, content_uri=$uri, mediastore_id=$ms, volume_kind=$vk WHERE id=$id";
            cmd.Parameters.AddWithValue("$path", newLocation.FilePath);
            cmd.Parameters.AddWithValue("$uri", (object?)newLocation.ContentUri ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ms", newLocation.MediaStoreId);
            cmd.Parameters.AddWithValue("$vk", (int)newLocation.VolumeKind);
            cmd.Parameters.AddWithValue("$id", id.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public ValueTask<Result> UpdateStatsAsync(TrackId id, TrackStats stats, CancellationToken cancellationToken) =>
        WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE tracks SET play_count=$pc, skip_count=$sc, last_played=$lp, rating=$r, favorite=$f WHERE id=$id";
            cmd.Parameters.AddWithValue("$pc", stats.PlayCount);
            cmd.Parameters.AddWithValue("$sc", stats.SkipCount);
            cmd.Parameters.AddWithValue("$lp", stats.LastPlayedUtc.HasValue ? stats.LastPlayedUtc.Value.Ticks : DBNull.Value);
            cmd.Parameters.AddWithValue("$r", (int)stats.Rating);
            cmd.Parameters.AddWithValue("$f", stats.IsFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public ValueTask<Result> RemoveTracksAsync(ReadOnlyMemory<TrackId> ids, CancellationToken cancellationToken)
    {
        TrackId[] copy = ids.ToArray();
        return WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM tracks WHERE id=$id";
            SqliteParameter p = cmd.Parameters.Add("$id", SqliteType.Integer);
            cmd.Prepare();
            foreach (TrackId id in copy)
            {
                p.Value = id.Value;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<LibraryFolder>> GetFoldersAsync(CancellationToken cancellationToken)
    {
        EnsureInitialized();
        var list = new List<LibraryFolder>();
        await using SqliteConnection conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, path, volume_kind, enabled, recursive, added_utc, last_scanned_utc FROM folders ORDER BY path";
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new LibraryFolder(
                new LibraryFolderId(r.GetInt64(0)),
                r.GetString(1),
                (StorageVolumeKind)r.GetInt32(2),
                r.GetInt32(3) != 0,
                r.GetInt32(4) != 0,
                new DateTime(r.GetInt64(5), DateTimeKind.Utc),
                r.IsDBNull(6) ? null : new DateTime(r.GetInt64(6), DateTimeKind.Utc)));
        }

        return list;
    }

    public async ValueTask<Result<LibraryFolder>> AddFolderAsync(string path, StorageVolumeKind kind, bool recursive, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        if (string.IsNullOrWhiteSpace(path))
        {
            return Result<LibraryFolder>.Fail(ErrorCode.InvalidArgument, "Ruta vacía.");
        }

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full))
        {
            return Result<LibraryFolder>.Fail(ErrorCode.DirectoryNotFound, full);
        }

        DateTime now = DateTime.UtcNow;
        long newId = 0;
        Result r = await WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO folders(path, volume_kind, enabled, recursive, added_utc) VALUES ($p, $k, 1, $r, $t)
                ON CONFLICT(path) DO UPDATE SET enabled = 1, recursive = excluded.recursive
                RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$p", full);
            cmd.Parameters.AddWithValue("$k", (int)kind);
            cmd.Parameters.AddWithValue("$r", recursive ? 1 : 0);
            cmd.Parameters.AddWithValue("$t", now.Ticks);
            newId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }, cancellationToken).ConfigureAwait(false);

        return r.IsSuccess
            ? Result<LibraryFolder>.Ok(new LibraryFolder(new LibraryFolderId(newId), full, kind, true, recursive, now, null))
            : Result<LibraryFolder>.Fail(r.Error, r.Detail);
    }

    public ValueTask<Result> RemoveFolderAsync(LibraryFolderId id, bool removeTracks, CancellationToken cancellationToken) =>
        WriteAsync(async (conn, tx, ct) =>
        {
            if (removeTracks)
            {
                await using SqliteCommand del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM tracks WHERE folder_id = $id";
                del.Parameters.AddWithValue("$id", id.Value);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM folders WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public ValueTask<Result> SetFolderEnabledAsync(LibraryFolderId id, bool enabled, CancellationToken cancellationToken) =>
        WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE folders SET enabled = $e WHERE id = $id";
            cmd.Parameters.AddWithValue("$e", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public ValueTask<Result> MarkFolderScannedAsync(LibraryFolderId id, DateTime scannedUtc, CancellationToken cancellationToken) =>
        WriteAsync(async (conn, tx, ct) =>
        {
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE folders SET last_scanned_utc = $t WHERE id = $id";
            cmd.Parameters.AddWithValue("$t", scannedUtc.Ticks);
            cmd.Parameters.AddWithValue("$id", id.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Compacta el WAL y actualiza estadísticas del planificador (mantenimiento ocasional).</summary>
    public ValueTask<Result> OptimizeAsync(CancellationToken cancellationToken) =>
        WriteAsync(async (conn, tx, ct) =>
        {
            _ = tx;
            await ExecAsync(conn, null, "PRAGMA optimize;", ct).ConfigureAwait(false);
        }, cancellationToken, useTransaction: false);

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        _writeGate.Dispose();
        return ValueTask.CompletedTask;
    }

    // ------------------------------------------------------------------ Helpers

    internal void EnsureInitialized()
    {
        if (!_initialized)
        {
            throw new InvalidOperationException("SqliteLibraryRepository.InitializeAsync no se ha llamado.");
        }
    }

    internal async ValueTask<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await ExecAsync(conn, null, LibrarySchema.ConnectionPragmas, ct).ConfigureAwait(false);
        return conn;
    }

    internal delegate Task WriteBody(SqliteConnection conn, SqliteTransaction? tx, CancellationToken ct);

    internal async ValueTask<Result> WriteAsync(WriteBody body, CancellationToken ct, bool useTransaction = true)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenAsync(ct).ConfigureAwait(false);
            if (!useTransaction)
            {
                await body(conn, null, ct).ConfigureAwait(false);
                return Result.Ok;
            }

            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await body(conn, tx, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return Result.Ok;
        }
        catch (OperationCanceledException)
        {
            return Result.Fail(ErrorCode.Cancelled);
        }
        catch (SqliteException ex)
        {
            Logger.Exception(LogCategory.Database, ex, "Escritura SQLite");
            return Result.Fail(ex.SqliteErrorCode == 13 ? ErrorCode.DiskFull : ErrorCode.DatabaseError, ex.Message);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    internal delegate Task<Result<T>> TransactionBody<T>(SqliteConnection conn, SqliteTransaction tx, CancellationToken ct);

    /// <summary>
    /// Escritura transaccional con resultado: si el cuerpo devuelve un fallo se hace rollback.
    /// Comparte el mismo cerrojo de escritor que el resto del repositorio (WAL = un escritor).
    /// </summary>
    internal async ValueTask<Result<T>> WriteAsync<T>(TransactionBody<T> body, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            Result<T> result = await body(conn, tx, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return Result<T>.Fail(ErrorCode.Cancelled);
        }
        catch (SqliteException ex)
        {
            Logger.Exception(LogCategory.Database, ex, "Escritura SQLite");
            return Result<T>.Fail(ex.SqliteErrorCode == 13 ? ErrorCode.DiskFull : ErrorCode.DatabaseError, ex.Message);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    internal static async Task ExecAsync(SqliteConnection conn, SqliteTransaction? tx, string sql, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<object?> ScalarAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private static void AppendWhere(StringBuilder sql, SqliteCommand cmd, TrackQuery q)
    {
        bool any = false;
        void And(StringBuilder sb)
        {
            sb.Append(any ? " AND " : " WHERE ");
            any = true;
        }

        string? match = BuildFtsMatch(q.SearchText);
        if (match is not null)
        {
            And(sql);
            sql.Append("t.id IN (SELECT rowid FROM tracks_fts WHERE tracks_fts MATCH $match)");
            cmd.Parameters.AddWithValue("$match", match);
        }

        if (!string.IsNullOrEmpty(q.ArtistFilter))
        {
            And(sql);
            sql.Append("(t.artist = $artist COLLATE NOCASE OR t.album_artist = $artist COLLATE NOCASE)");
            cmd.Parameters.AddWithValue("$artist", q.ArtistFilter);
        }

        if (!string.IsNullOrEmpty(q.AlbumFilter))
        {
            And(sql);
            sql.Append("t.album = $album COLLATE NOCASE");
            cmd.Parameters.AddWithValue("$album", q.AlbumFilter);
        }

        if (!string.IsNullOrEmpty(q.GenreFilter))
        {
            And(sql);
            sql.Append("t.genre = $genre COLLATE NOCASE");
            cmd.Parameters.AddWithValue("$genre", q.GenreFilter);
        }

        if (q.FolderFilter.IsValid)
        {
            And(sql);
            sql.Append("t.folder_id = $folder");
            cmd.Parameters.AddWithValue("$folder", q.FolderFilter.Value);
        }

        if (q.FavoritesOnly)
        {
            And(sql);
            sql.Append("t.favorite = 1");
        }
    }

    /// <summary>
    /// Convierte texto libre en una consulta FTS5 segura: cada palabra normalizada se entrecomilla
    /// (sin operadores inyectables) y se busca por prefijo; todas deben aparecer.
    /// </summary>
    internal static string? BuildFtsMatch(string? text)
    {
        string normalized = SearchNormalizer.Normalize(text);
        if (normalized.Length == 0)
        {
            return null;
        }

        var sb = new StringBuilder(normalized.Length + 16);
        foreach (string token in normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append('"').Append(token.Replace("\"", "\"\"", StringComparison.Ordinal)).Append("\"*");
        }

        return sb.ToString();
    }

    internal static string OrderBy(TrackField field, SortDirection direction)
    {
        string dir = direction == SortDirection.Descending ? " DESC" : " ASC";
        return field switch
        {
            TrackField.Title => "t.sort_title" + dir + ", t.id",
            TrackField.Artist or TrackField.AlbumArtist => "t.sort_artist" + dir + ", t.sort_album, t.disc_no, t.track_no, t.id",
            TrackField.Album => "t.sort_album" + dir + ", t.disc_no, t.track_no, t.id",
            TrackField.Genre => "t.genre COLLATE NOCASE" + dir + ", t.sort_title",
            TrackField.Year => "t.year" + dir + ", t.sort_album, t.track_no",
            TrackField.TrackNumber => "t.disc_no" + dir + ", t.track_no" + dir,
            TrackField.DiscNumber => "t.disc_no" + dir + ", t.track_no",
            TrackField.Duration => "t.duration_ms" + dir,
            TrackField.DateAdded => "t.date_added" + dir + ", t.id",
            TrackField.LastPlayed => "t.last_played" + dir + ", t.id",
            TrackField.PlayCount => "t.play_count" + dir + ", t.sort_title",
            TrackField.Rating => "t.rating" + dir + ", t.sort_title",
            TrackField.FilePath => "t.path" + dir,
            TrackField.Format => "t.format" + dir + ", t.sort_title",
            TrackField.BitrateKbps => "t.bitrate" + dir,
            TrackField.SampleRate => "t.sample_rate" + dir,
            _ => "t.sort_title" + dir,
        };
    }
}
