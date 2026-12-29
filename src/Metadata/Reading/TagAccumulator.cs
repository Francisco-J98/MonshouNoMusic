using System;
using System.Globalization;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Metadata.Reading;

/// <summary>
/// Acumula campos de tags de cualquier formato (ID3v2, Vorbis Comments) con nombres normalizados
/// y produce <see cref="TrackMetadata"/> + <see cref="ReplayGainInfo"/>. Tolerante: los valores
/// mal formados se ignoran.
/// </summary>
internal sealed class TagAccumulator
{
    private const int MaxKeyLength = 64;

    /// <summary>Duración máxima creíble; por encima, la cabecera es falsa o está dañada.</summary>
    private const double MaxDurationSeconds = 30 * 24 * 3600;

    public string Title = string.Empty;
    public string Artist = string.Empty;
    public string AlbumArtist = string.Empty;
    public string Album = string.Empty;
    public string Genre = string.Empty;
    public string Composer = string.Empty;
    public string Comment = string.Empty;
    public string Lyrics = string.Empty;
    public int Year;
    public int TrackNumber;
    public int TrackTotal;
    public int DiscNumber;
    public int DiscTotal;
    public float TrackGain = float.NaN;
    public float TrackPeak = float.NaN;
    public float AlbumGain = float.NaN;
    public float AlbumPeak = float.NaN;
    public bool HasArtwork;

    /// <summary>Aplica un campo con clave de estilo Vorbis (TITLE, ARTIST, REPLAYGAIN_TRACK_GAIN…).</summary>
    public void Set(ReadOnlySpan<char> key, string value)
    {
        if (value.Length == 0 || key.Length > MaxKeyLength)
        {
            return;
        }

        // Los tags son datos ajenos: sin límite, un fichero podía meter millones de caracteres (y nulos) en la
        // base de datos, la interfaz, la notificación y D-Bus. Mismos límites que al escribir.
        bool lyrics = key.Equals("LYRICS", StringComparison.OrdinalIgnoreCase) || key.Equals("UNSYNCEDLYRICS", StringComparison.OrdinalIgnoreCase);
        bool comment = key.Equals("COMMENT", StringComparison.OrdinalIgnoreCase) || key.Equals("DESCRIPTION", StringComparison.OrdinalIgnoreCase);
        value = TextSanitizer.Clean(
            value,
            lyrics ? MetadataSanitizer.MaxLyricsLength : comment ? MetadataSanitizer.MaxFieldLength * 8 : MetadataSanitizer.MaxFieldLength,
            multiline: lyrics || comment);
        if (value.Length == 0)
        {
            return;
        }

        switch (key.ToString().ToUpperInvariant())
        {
            case "TITLE": Title = First(Title, value); break;
            case "ARTIST": Artist = Join(Artist, value); break;
            case "ALBUMARTIST":
            case "ALBUM ARTIST":
            case "ALBUM_ARTIST": AlbumArtist = First(AlbumArtist, value); break;
            case "ALBUM": Album = First(Album, value); break;
            case "GENRE": Genre = First(Genre, NormalizeId3Genre(value)); break;
            case "COMPOSER": Composer = Join(Composer, value); break;
            case "COMMENT":
            case "DESCRIPTION": Comment = First(Comment, value); break;
            case "LYRICS":
            case "UNSYNCEDLYRICS": Lyrics = First(Lyrics, value); break;
            case "DATE":
            case "YEAR":
            case "ORIGINALDATE": if (Year == 0) { Year = ParseYear(value); } break;
            case "TRACKNUMBER": ParsePair(value, ref TrackNumber, ref TrackTotal); break;
            case "TRACKTOTAL":
            case "TOTALTRACKS": TrackTotal = ParseInt(value); break;
            case "DISCNUMBER": ParsePair(value, ref DiscNumber, ref DiscTotal); break;
            case "DISCTOTAL":
            case "TOTALDISCS": DiscTotal = ParseInt(value); break;
            case "REPLAYGAIN_TRACK_GAIN": TrackGain = ParseGain(value); break;
            case "REPLAYGAIN_TRACK_PEAK": TrackPeak = ParseFloat(value); break;
            case "REPLAYGAIN_ALBUM_GAIN": AlbumGain = ParseGain(value); break;
            case "REPLAYGAIN_ALBUM_PEAK": AlbumPeak = ParseFloat(value); break;
        }
    }

    public TrackMetadata ToMetadata() => new()
    {
        Title = Title,
        Artist = Artist,
        AlbumArtist = AlbumArtist,
        Album = Album,
        Genre = Genre,
        Composer = Composer,
        Comment = Comment,
        Lyrics = Lyrics,
        Year = Year,
        TrackNumber = TrackNumber,
        TrackTotal = TrackTotal,
        DiscNumber = DiscNumber,
        DiscTotal = DiscTotal,
    };

    public ReplayGainInfo ToReplayGain() => new(TrackGain, TrackPeak, AlbumGain, AlbumPeak);

    private static string First(string current, string value) => current.Length == 0 ? value : current;

    private static string Join(string current, string value) =>
        current.Length == 0 ? value
        : current.Length + value.Length + 2 > MetadataSanitizer.MaxFieldLength || current.Contains(value, StringComparison.OrdinalIgnoreCase) ? current
        : current + "; " + value;

    /// <summary>Segundos calculados desde una cabecera → duración; valores absurdos dan cero en vez de desbordar.</summary>
    internal static TimeSpan ToDuration(double seconds) =>
        seconds > 0 && seconds <= MaxDurationSeconds ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    internal static int ParseInt(ReadOnlySpan<char> s)
    {
        s = s.Trim();
        int end = 0;
        while (end < s.Length && char.IsAsciiDigit(s[end]))
        {
            end++;
        }

        return end > 0 && int.TryParse(s[..end], NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : 0;
    }

    internal static int ParseYear(ReadOnlySpan<char> s)
    {
        int y = ParseInt(s.Length >= 4 ? s[..4] : s);
        return y is >= 1000 and <= 2999 ? y : 0;
    }

    private static void ParsePair(ReadOnlySpan<char> s, ref int number, ref int total)
    {
        int slash = s.IndexOf('/');
        number = ParseInt(slash >= 0 ? s[..slash] : s);
        if (slash >= 0)
        {
            total = ParseInt(s[(slash + 1)..]);
        }
    }

    private static float ParseGain(ReadOnlySpan<char> s)
    {
        s = s.Trim();
        if (s.EndsWith("dB", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^2].TrimEnd();
        }

        return ParseFloat(s);
    }

    private static float ParseFloat(ReadOnlySpan<char> s) =>
        float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : float.NaN;

    /// <summary>ID3v1 genres referenciados como "(17)" o "17" en ID3v2.</summary>
    private static string NormalizeId3Genre(string value)
    {
        ReadOnlySpan<char> s = value.AsSpan().Trim();
        if (s.Length > 2 && s[0] == '(' && s.IndexOf(')') > 1)
        {
            int close = s.IndexOf(')');
            string rest = new string(s[(close + 1)..]).Trim();
            if (rest.Length > 0)
            {
                return rest;
            }

            s = s[1..close];
        }

        if (s.Length is > 0 and <= 3 && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id < Id3v1Genres.Length)
        {
            return Id3v1Genres[id];
        }

        return value;
    }

    internal static readonly string[] Id3v1Genres =
    [
        "Blues", "Classic Rock", "Country", "Dance", "Disco", "Funk", "Grunge", "Hip-Hop", "Jazz", "Metal", "New Age", "Oldies",
        "Other", "Pop", "R&B", "Rap", "Reggae", "Rock", "Techno", "Industrial", "Alternative", "Ska", "Death Metal", "Pranks",
        "Soundtrack", "Euro-Techno", "Ambient", "Trip-Hop", "Vocal", "Jazz+Funk", "Fusion", "Trance", "Classical", "Instrumental",
        "Acid", "House", "Game", "Sound Clip", "Gospel", "Noise", "AlternRock", "Bass", "Soul", "Punk", "Space", "Meditative",
        "Instrumental Pop", "Instrumental Rock", "Ethnic", "Gothic", "Darkwave", "Techno-Industrial", "Electronic", "Pop-Folk",
        "Eurodance", "Dream", "Southern Rock", "Comedy", "Cult", "Gangsta", "Top 40", "Christian Rap", "Pop/Funk", "Jungle",
        "Native American", "Cabaret", "New Wave", "Psychedelic", "Rave", "Showtunes", "Trailer", "Lo-Fi", "Tribal", "Acid Punk",
        "Acid Jazz", "Polka", "Retro", "Musical", "Rock & Roll", "Hard Rock",
    ];
}
