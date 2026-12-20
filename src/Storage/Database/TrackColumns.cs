using System;
using Microsoft.Data.Sqlite;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Storage.Database;

/// <summary>Mapeo fila ↔ <see cref="Track"/> (orden de columnas fijo y centralizado).</summary>
internal static class TrackColumns
{
    public const string Select = """
        SELECT id, IFNULL(folder_id,0), path, content_uri, mediastore_id, volume_kind, file_size, file_mtime, date_added,
               title, artist, album_artist, album, genre, composer, comment, lyrics,
               year, track_no, track_total, disc_no, disc_total,
               format, duration_ms, sample_rate, channels, bits, bitrate,
               rg_track_gain, rg_track_peak, rg_album_gain, rg_album_peak,
               artwork_hash, lyrics_path, play_count, skip_count, last_played, rating, favorite
        FROM tracks
        """;

    public const string Upsert = """
        INSERT INTO tracks(folder_id, path, content_uri, mediastore_id, volume_kind, file_size, file_mtime, date_added,
            title, artist, album_artist, album, genre, composer, comment, lyrics,
            year, track_no, track_total, disc_no, disc_total,
            format, duration_ms, sample_rate, channels, bits, bitrate,
            rg_track_gain, rg_track_peak, rg_album_gain, rg_album_peak,
            artwork_hash, lyrics_path, sort_title, sort_artist, sort_album, search_key)
        VALUES ($folder, $path, $uri, $ms, $vk, $size, $mtime, $added,
            $title, $artist, $aartist, $album, $genre, $composer, $comment, $lyrics,
            $year, $tno, $ttot, $dno, $dtot,
            $fmt, $dur, $sr, $ch, $bits, $br,
            $rgtg, $rgtp, $rgag, $rgap,
            $art, $lrc, $stitle, $sartist, $salbum, $search)
        ON CONFLICT(path) DO UPDATE SET
            folder_id=excluded.folder_id, content_uri=excluded.content_uri, mediastore_id=excluded.mediastore_id,
            volume_kind=excluded.volume_kind, file_size=excluded.file_size, file_mtime=excluded.file_mtime,
            title=excluded.title, artist=excluded.artist, album_artist=excluded.album_artist, album=excluded.album,
            genre=excluded.genre, composer=excluded.composer, comment=excluded.comment, lyrics=excluded.lyrics,
            year=excluded.year, track_no=excluded.track_no, track_total=excluded.track_total,
            disc_no=excluded.disc_no, disc_total=excluded.disc_total,
            format=excluded.format, duration_ms=excluded.duration_ms, sample_rate=excluded.sample_rate,
            channels=excluded.channels, bits=excluded.bits, bitrate=excluded.bitrate,
            rg_track_gain=excluded.rg_track_gain, rg_track_peak=excluded.rg_track_peak,
            rg_album_gain=excluded.rg_album_gain, rg_album_peak=excluded.rg_album_peak,
            artwork_hash=excluded.artwork_hash, lyrics_path=excluded.lyrics_path,
            sort_title=excluded.sort_title, sort_artist=excluded.sort_artist, sort_album=excluded.sort_album,
            search_key=excluded.search_key;
        """;

    private static readonly string[] s_parameterNames =
    [
        "$folder", "$path", "$uri", "$ms", "$vk", "$size", "$mtime", "$added",
        "$title", "$artist", "$aartist", "$album", "$genre", "$composer", "$comment", "$lyrics",
        "$year", "$tno", "$ttot", "$dno", "$dtot",
        "$fmt", "$dur", "$sr", "$ch", "$bits", "$br",
        "$rgtg", "$rgtp", "$rgag", "$rgap",
        "$art", "$lrc", "$stitle", "$sartist", "$salbum", "$search",
    ];

    public static void CreateParameters(SqliteCommand cmd)
    {
        foreach (string name in s_parameterNames)
        {
            cmd.Parameters.Add(new SqliteParameter(name, null));
        }
    }

    public static void Bind(SqliteCommand cmd, Track t)
    {
        TrackMetadata m = t.Metadata;
        SqliteParameterCollection p = cmd.Parameters;
        p["$folder"].Value = t.FolderId.IsValid ? t.FolderId.Value : DBNull.Value;
        p["$path"].Value = t.Location.FilePath;
        p["$uri"].Value = (object?)t.Location.ContentUri ?? DBNull.Value;
        p["$ms"].Value = t.Location.MediaStoreId;
        p["$vk"].Value = (int)t.Location.VolumeKind;
        p["$size"].Value = t.FileSizeBytes;
        p["$mtime"].Value = t.FileModifiedUtc.Ticks;
        p["$added"].Value = (t.DateAddedUtc == default ? DateTime.UtcNow : t.DateAddedUtc).Ticks;
        p["$title"].Value = m.Title;
        p["$artist"].Value = m.Artist;
        p["$aartist"].Value = m.AlbumArtist;
        p["$album"].Value = m.Album;
        p["$genre"].Value = m.Genre;
        p["$composer"].Value = m.Composer;
        p["$comment"].Value = m.Comment;
        p["$lyrics"].Value = m.Lyrics;
        p["$year"].Value = m.Year;
        p["$tno"].Value = m.TrackNumber;
        p["$ttot"].Value = m.TrackTotal;
        p["$dno"].Value = m.DiscNumber;
        p["$dtot"].Value = m.DiscTotal;
        p["$fmt"].Value = (int)t.Audio.Format;
        p["$dur"].Value = (long)t.Audio.Duration.TotalMilliseconds;
        p["$sr"].Value = t.Audio.SampleRate;
        p["$ch"].Value = t.Audio.Channels;
        p["$bits"].Value = t.Audio.BitsPerSample;
        p["$br"].Value = t.Audio.BitrateKbps;
        p["$rgtg"].Value = NullIfNaN(t.ReplayGain.TrackGainDb);
        p["$rgtp"].Value = NullIfNaN(t.ReplayGain.TrackPeak);
        p["$rgag"].Value = NullIfNaN(t.ReplayGain.AlbumGainDb);
        p["$rgap"].Value = NullIfNaN(t.ReplayGain.AlbumPeak);
        p["$art"].Value = unchecked((long)t.Artwork.Hash);
        p["$lrc"].Value = (object?)t.LyricsFilePath ?? DBNull.Value;
        string title = t.DisplayTitle;
        p["$stitle"].Value = SearchNormalizer.Normalize(StripArticle(title));
        p["$sartist"].Value = SearchNormalizer.Normalize(StripArticle(m.EffectiveAlbumArtist));
        p["$salbum"].Value = SearchNormalizer.Normalize(StripArticle(m.Album));
        p["$search"].Value = SearchNormalizer.Normalize(string.Concat(title, " ", m.Artist, " ", m.AlbumArtist, " ", m.Album, " ", m.Genre, " ", m.Composer));
    }

    public static Track Read(SqliteDataReader r)
    {
        var metadata = new TrackMetadata
        {
            Title = r.GetString(9),
            Artist = r.GetString(10),
            AlbumArtist = r.GetString(11),
            Album = r.GetString(12),
            Genre = r.GetString(13),
            Composer = r.GetString(14),
            Comment = r.GetString(15),
            Lyrics = r.GetString(16),
            Year = r.GetInt32(17),
            TrackNumber = r.GetInt32(18),
            TrackTotal = r.GetInt32(19),
            DiscNumber = r.GetInt32(20),
            DiscTotal = r.GetInt32(21),
        };

        var audio = new AudioProperties((AudioFormat)r.GetInt32(22), TimeSpan.FromMilliseconds(r.GetInt64(23)), r.GetInt32(24), r.GetInt32(25), r.GetInt32(26), r.GetInt32(27));
        var rg = new ReplayGainInfo(NaNIfNull(r, 28), NaNIfNull(r, 29), NaNIfNull(r, 30), NaNIfNull(r, 31));
        var stats = new TrackStats(r.GetInt32(34), r.GetInt32(35), r.IsDBNull(36) ? null : new DateTime(r.GetInt64(36), DateTimeKind.Utc), (byte)r.GetInt32(37), r.GetInt32(38) != 0);
        return new Track
        {
            Id = new TrackId(r.GetInt64(0)),
            FolderId = new LibraryFolderId(r.GetInt64(1)),
            Location = new StorageLocation(r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4), (StorageVolumeKind)r.GetInt32(5)),
            FileSizeBytes = r.GetInt64(6),
            FileModifiedUtc = new DateTime(r.GetInt64(7), DateTimeKind.Utc),
            DateAddedUtc = new DateTime(r.GetInt64(8), DateTimeKind.Utc),
            Metadata = metadata,
            Audio = audio,
            ReplayGain = rg,
            Artwork = new ArtworkKey(unchecked((ulong)r.GetInt64(32))),
            LyricsFilePath = r.IsDBNull(33) ? null : r.GetString(33),
            Stats = stats,
        };
    }

    /// <summary>Ignora artículos iniciales al ordenar ("The Beatles" → "Beatles").</summary>
    private static string StripArticle(string value)
    {
        ReadOnlySpan<char> s = value.AsSpan().TrimStart();
        foreach (string article in (ReadOnlySpan<string>)["The ", "A ", "An ", "El ", "La ", "Los ", "Las "])
        {
            if (s.StartsWith(article, StringComparison.OrdinalIgnoreCase) && s.Length > article.Length)
            {
                return new string(s[article.Length..]);
            }
        }

        return value;
    }

    private static object NullIfNaN(float v) => float.IsNaN(v) ? DBNull.Value : v;

    private static float NaNIfNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? float.NaN : (float)r.GetDouble(i);
}
