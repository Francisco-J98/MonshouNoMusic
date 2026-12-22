namespace MonshouNoMusic.Storage.Database;

/// <summary>
/// Esquema SQLite versionado (<c>PRAGMA user_version</c>). Cada migración es idempotente y se aplica
/// dentro de una transacción. Índices pensados para ordenar/filtrar +50.000 pistas sin escanear
/// la tabla completa, y búsqueda de texto con FTS5 (prefijos, sin diacríticos).
/// </summary>
internal static class LibrarySchema
{
    public const int CurrentVersion = 2;

    public const string ConnectionPragmas =
        "PRAGMA foreign_keys=ON; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY; PRAGMA busy_timeout=5000; PRAGMA cache_size=-8000;";

    public const string V1 = """
        CREATE TABLE IF NOT EXISTS folders(
            id               INTEGER PRIMARY KEY,
            path             TEXT    NOT NULL UNIQUE,
            volume_kind      INTEGER NOT NULL DEFAULT 0,
            enabled          INTEGER NOT NULL DEFAULT 1,
            recursive        INTEGER NOT NULL DEFAULT 1,
            added_utc        INTEGER NOT NULL,
            last_scanned_utc INTEGER
        );

        CREATE TABLE IF NOT EXISTS tracks(
            id            INTEGER PRIMARY KEY,
            folder_id     INTEGER REFERENCES folders(id) ON DELETE SET NULL,
            path          TEXT    NOT NULL UNIQUE,
            content_uri   TEXT,
            mediastore_id INTEGER NOT NULL DEFAULT 0,
            volume_kind   INTEGER NOT NULL DEFAULT 0,
            file_size     INTEGER NOT NULL DEFAULT 0,
            file_mtime    INTEGER NOT NULL DEFAULT 0,
            date_added    INTEGER NOT NULL DEFAULT 0,
            title TEXT NOT NULL DEFAULT '', artist TEXT NOT NULL DEFAULT '', album_artist TEXT NOT NULL DEFAULT '',
            album TEXT NOT NULL DEFAULT '', genre TEXT NOT NULL DEFAULT '', composer TEXT NOT NULL DEFAULT '',
            comment TEXT NOT NULL DEFAULT '', lyrics TEXT NOT NULL DEFAULT '',
            year INTEGER NOT NULL DEFAULT 0, track_no INTEGER NOT NULL DEFAULT 0, track_total INTEGER NOT NULL DEFAULT 0,
            disc_no INTEGER NOT NULL DEFAULT 0, disc_total INTEGER NOT NULL DEFAULT 0,
            format INTEGER NOT NULL DEFAULT 0, duration_ms INTEGER NOT NULL DEFAULT 0, sample_rate INTEGER NOT NULL DEFAULT 0,
            channels INTEGER NOT NULL DEFAULT 0, bits INTEGER NOT NULL DEFAULT 0, bitrate INTEGER NOT NULL DEFAULT 0,
            rg_track_gain REAL, rg_track_peak REAL, rg_album_gain REAL, rg_album_peak REAL,
            artwork_hash  INTEGER NOT NULL DEFAULT 0,
            lyrics_path   TEXT,
            play_count INTEGER NOT NULL DEFAULT 0, skip_count INTEGER NOT NULL DEFAULT 0, last_played INTEGER,
            rating INTEGER NOT NULL DEFAULT 0, favorite INTEGER NOT NULL DEFAULT 0,
            sort_title TEXT NOT NULL DEFAULT '', sort_artist TEXT NOT NULL DEFAULT '', sort_album TEXT NOT NULL DEFAULT '',
            search_key TEXT NOT NULL DEFAULT ''
        );

        CREATE INDEX IF NOT EXISTS ix_tracks_title   ON tracks(sort_title);
        CREATE INDEX IF NOT EXISTS ix_tracks_artist  ON tracks(sort_artist, sort_album, disc_no, track_no);
        CREATE INDEX IF NOT EXISTS ix_tracks_album   ON tracks(sort_album, disc_no, track_no);
        CREATE INDEX IF NOT EXISTS ix_tracks_genre   ON tracks(genre COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS ix_tracks_folder  ON tracks(folder_id);
        CREATE INDEX IF NOT EXISTS ix_tracks_added   ON tracks(date_added DESC);
        CREATE INDEX IF NOT EXISTS ix_tracks_played  ON tracks(last_played DESC);
        CREATE INDEX IF NOT EXISTS ix_tracks_fav     ON tracks(favorite) WHERE favorite = 1;

        CREATE VIRTUAL TABLE IF NOT EXISTS tracks_fts USING fts5(
            search_key, content='tracks', content_rowid='id', tokenize='unicode61 remove_diacritics 2');

        CREATE TRIGGER IF NOT EXISTS tracks_ai AFTER INSERT ON tracks BEGIN
            INSERT INTO tracks_fts(rowid, search_key) VALUES (new.id, new.search_key);
        END;
        CREATE TRIGGER IF NOT EXISTS tracks_ad AFTER DELETE ON tracks BEGIN
            INSERT INTO tracks_fts(tracks_fts, rowid, search_key) VALUES ('delete', old.id, old.search_key);
        END;
        CREATE TRIGGER IF NOT EXISTS tracks_au AFTER UPDATE OF search_key ON tracks BEGIN
            INSERT INTO tracks_fts(tracks_fts, rowid, search_key) VALUES ('delete', old.id, old.search_key);
            INSERT INTO tracks_fts(rowid, search_key) VALUES (new.id, new.search_key);
        END;

        CREATE TABLE IF NOT EXISTS playlists(
            id           INTEGER PRIMARY KEY,
            name         TEXT    NOT NULL,
            kind         INTEGER NOT NULL DEFAULT 0,
            smart_json   TEXT,
            created_utc  INTEGER NOT NULL,
            modified_utc INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS playlist_items(
            playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
            position    INTEGER NOT NULL,
            track_id    INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
            PRIMARY KEY (playlist_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_playlist_items_track ON playlist_items(track_id);
        """;

    /// <summary>
    /// v2 (1.1.0): historial de reproducciones para las estadísticas por periodo y posición guardada de las
    /// pistas largas. El historial se siembra con la última reproducción conocida de cada pista para que la
    /// pantalla no nazca vacía. Solo añade tablas: una base v1 se actualiza sin tocar sus datos.
    /// </summary>
    public const string V2 = """
        CREATE TABLE IF NOT EXISTS play_history(
            id         INTEGER PRIMARY KEY,
            track_id   INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
            played_utc INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_play_history_time  ON play_history(played_utc);
        CREATE INDEX IF NOT EXISTS ix_play_history_track ON play_history(track_id);

        INSERT INTO play_history(track_id, played_utc)
            SELECT id, last_played FROM tracks
            WHERE last_played IS NOT NULL AND play_count > 0;

        CREATE TABLE IF NOT EXISTS track_resume(
            track_id    INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,
            position_ms INTEGER NOT NULL,
            updated_utc INTEGER NOT NULL
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// Carpeta de una pista: la ruta hasta la última barra incluida, siempre con «/». SQLite no tiene
    /// «última aparición de»: <c>rtrim(ruta, ruta-sin-barras)</c> quita por la derecha todo lo que no es barra.
    /// </summary>
    public const string DirectoryExpr =
        "rtrim(replace(t.path, char(92), '/'), replace(replace(t.path, char(92), '/'), '/', ''))";
}
