using System.Text;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.Storage.Settings;
using MonshouNoMusic.UI.Data;

namespace MonshouNoMusic.FuzzTargets;

/// <summary>Propiedad incumplida: se distingue de una excepción del propio código de producción.</summary>
public sealed class PropertyViolationException(string message) : Exception(message);

/// <summary>
/// Un método por objetivo. Reciben los bytes que genera el fuzzer; cualquier excepción que salga de aquí
/// (del código de producción o <see cref="PropertyViolationException"/>) es un hallazgo.
/// </summary>
public static class Targets
{
    private const long MaxAllocation = 256L << 20;

    private static readonly string s_scratch = Path.Join(Path.GetTempPath(), "mnm-fuzz-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static readonly IFormatTagWriter[] s_writers = [new FlacTagWriter(), new OggVorbisTagWriter(), new WavTagWriter(), new Mp3TagWriter()];

    public static readonly IReadOnlyDictionary<string, Action<byte[]>> All = new Dictionary<string, Action<byte[]>>
    {
        ["flac"] = Flac,
        ["tags"] = Tags,
        ["text"] = Text,
    };

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new PropertyViolationException(message);
        }
    }

    // ------------------------------------------------------------------ FLAC

    /// <summary>Lectura completa y saltos: muestras finitas, memoria acotada y sin bucles.</summary>
    public static void Flac(byte[] data)
    {
        using var decoder = new FlacDecoder();
        float[] buffer = new float[8192];
        if (decoder.Open(new MemoryStream(data, writable: false), leaveOpen: false).IsFailure)
        {
            Require(decoder.Read(buffer) <= 0, "leer sin abrir debe fallar");
            return;
        }

        for (int calls = 0; calls < 256; calls++)
        {
            int n = decoder.Read(buffer);
            if (n <= 0)
            {
                break;
            }

            Require(n % decoder.Channels == 0, "lectura no alineada a canales");
            foreach (float s in buffer.AsSpan(0, n))
            {
                Require(float.IsFinite(s) && s is >= -1f and <= 1f, "muestra fuera de rango");
            }
        }

        long total = Math.Max(1, decoder.TotalFrames);
        foreach (long frame in (ReadOnlySpan<long>)[0, total / 2, total - 1, long.MaxValue])
        {
            if (decoder.SeekToFrame(frame).IsSuccess)
            {
                decoder.Read(buffer);
            }
        }
    }

    // ------------------------------------------------------------------ Etiquetas

    /// <summary>
    /// Leer, reescribir con una edición y volver a leer. Si el escritor acepta el fichero, el resultado debe
    /// devolver exactamente los campos pedidos, y una segunda escritura no debe cambiar ni un byte.
    /// </summary>
    public static void Tags(byte[] data)
    {
        Directory.CreateDirectory(s_scratch);
        string path = Path.Join(s_scratch, "input.bin");
        File.WriteAllBytes(path, data);
        long before = GC.GetTotalAllocatedBytes();
        var reader = new BasicMetadataReader();
        Result<MetadataReadResult> read = reader.Read(path, default);
        ReleaseArtwork(reader.ReadArtwork(path, default));
        if (read.IsFailure)
        {
            return;
        }

        Require(read.Value!.Audio is { SampleRate: >= 0, Channels: >= 0, BitrateKbps: >= 0 } audio && audio.Duration >= TimeSpan.Zero, "propiedades negativas");
        AudioFormat format = read.Value.Audio.Format;
        TrackMetadata wanted = MetadataSanitizer.Sanitize(read.Value.Metadata with { Title = "Título ñ漢", Album = "Álbum", Year = 1999, TrackNumber = 7, TrackTotal = 12 });
        foreach (ArtworkEdit artwork in (ReadOnlySpan<ArtworkEdit>)[ArtworkEdit.Keep, ArtworkEdit.Remove])
        {
            byte[]? first = Rewrite(format, data, wanted, artwork);
            if (first is null)
            {
                continue;
            }

            File.WriteAllBytes(path, first);
            Result<MetadataReadResult> again = reader.Read(path, default);
            Require(again.IsSuccess, "el fichero escrito no se puede leer");
            Require(again.Value!.Audio.Format == format, "el formato cambió");
            TrackMetadata got = again.Value.Metadata;
            Require(got.Title == wanted.Title, "título distinto");
            Require(got.Artist == wanted.Artist, "artista distinto");
            Require(got.Album == wanted.Album, "álbum distinto");
            Require(got.AlbumArtist == wanted.AlbumArtist, "artista del álbum distinto");
            Require(got.Composer == wanted.Composer, "compositor distinto");
            Require(got.Year == wanted.Year && got.TrackNumber == wanted.TrackNumber && got.TrackTotal == wanted.TrackTotal, "números distintos");
            Require(artwork.Kind != ArtworkEditKind.Remove || !again.Value.HasEmbeddedArtwork, "la carátula sigue ahí");
            byte[]? second = Rewrite(format, first, wanted, artwork);
            Require(second is not null && second.AsSpan().SequenceEqual(first), "reescribir lo mismo cambia el fichero");
        }

        Require(GC.GetTotalAllocatedBytes() - before < MaxAllocation, "memoria desproporcionada");
    }

    /// <summary>Escribe con el escritor del formato detectado; <c>null</c> si lo rechaza.</summary>
    internal static byte[]? WriteTags(byte[] source, TrackMetadata metadata, ArtworkEdit artwork)
    {
        Directory.CreateDirectory(s_scratch);
        string path = Path.Join(s_scratch, "write.bin");
        File.WriteAllBytes(path, source);
        Result<MetadataReadResult> read = new BasicMetadataReader().Read(path, default);
        return read.IsFailure ? null : Rewrite(read.Value!.Audio.Format, source, metadata, artwork);
    }

    private static byte[]? Rewrite(AudioFormat format, byte[] source, TrackMetadata metadata, ArtworkEdit artwork)
    {
        Result<TagWriteModel> model = TagWriteModel.Create(new TagEdit(metadata, artwork));
        Require(model.IsSuccess, "edición válida rechazada");
        IFormatTagWriter writer = Array.Find(s_writers, w => w.Format == format)!;
        using var output = new MemoryStream();
        try
        {
            writer.Rewrite(new MemoryStream(source, writable: false), output, model.Value!, default);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is TagWriteException or EndOfStreamException)
        {
            return null; // rechazo previsto: TagFileRewriter no toca el original
        }
    }

    private static void ReleaseArtwork(Result<ArtworkData> art)
    {
        if (art.IsSuccess)
        {
            Require(art.Value.Length > 0 && art.Value.Length <= art.Value.Buffer.Length, "longitud de carátula");
            System.Buffers.ArrayPool<byte>.Shared.Return(art.Value.Buffer);
        }
    }

    // ------------------------------------------------------------------ Texto

    private static SqliteLibraryRepository? s_repository;

    /// <summary>El primer byte elige el analizador; el resto es la entrada.</summary>
    public static void Text(byte[] data)
    {
        if (data.Length == 0)
        {
            return;
        }

        byte[] body = data[1..];
        switch (data[0] % 6)
        {
            case 0:
                string lrc = LrcFormat.Decode(body);
                string once = LrcFormat.Serialize(LrcFormat.Parse(lrc));
                LyricsDocument doc = LrcFormat.Parse(once);

                // Leer lo guardado y volver a guardarlo debe dar el mismo texto (punto fijo). Las marcas por palabra
                // <mm:ss> se descartan al leer y, anidadas, pueden formar otras nuevas: ahí solo se exige no fallar.
                Require(lrc.Contains('<', StringComparison.Ordinal) || LrcFormat.Serialize(doc) == once, "letra: guardar y releer la cambia");
                for (int i = 1; i < doc.Lines.Count; i++)
                {
                    Require(doc.Lines[i].TimeSeconds >= doc.Lines[i - 1].TimeSeconds, "letra desordenada");
                }

                _ = doc.FindLineIndex(1.5);
                break;
            case 1:
                foreach (M3u8PlaylistInterop.M3uEntry e in M3u8PlaylistInterop.Parse(Encoding.UTF8.GetString(body), out _))
                {
                    Require(e.DurationSeconds >= -1, "duración m3u");
                    string? local = M3u8PlaylistInterop.ToLocalPath(e.Location, "/music");
                    Require(local is null || local.Length > 0, "ruta vacía");
                }

                break;
            case 2:
                Result<SmartPlaylistDefinition> smart = SmartPlaylistJson.Deserialize(Encoding.UTF8.GetString(body));
                if (smart.IsSuccess)
                {
                    string json = SmartPlaylistJson.Serialize(smart.Value!);
                    Result<SmartPlaylistDefinition> back = SmartPlaylistJson.Deserialize(json);
                    Require(back.IsSuccess && SmartPlaylistJson.Serialize(back.Value!) == json, "lista inteligente: ida y vuelta");
                    if (SmartPlaylistQuery.Validate(smart.Value!).IsSuccess)
                    {
                        // Una definición válida siempre debe producir SQL que SQLite acepte.
                        RunSmart(smart.Value!);
                    }
                }

                break;
            case 3:
                if (JsonSettingsStore.TryParse(body, out AppSettings settings))
                {
                    string first = Json(settings);
                    Require(JsonSettingsStore.TryParse(Encoding.UTF8.GetBytes(first), out AppSettings again), "ajustes: no se releen");
                    Require(Json(again) == first, "ajustes: ida y vuelta");
                }

                break;
            case 4:
                PlaybackSession? session = SessionStore.Parse(body);
                Require(session is null || (session.Index < session.Queue.Length && double.IsFinite(session.PositionSeconds)), "sesión");
                break;
            default:
                Search(Encoding.UTF8.GetString(body));
                break;
        }
    }

    private static string Json(AppSettings settings)
    {
        var output = new System.Buffers.ArrayBufferWriter<byte>();
        JsonSettingsStore.Serialize(settings, output);
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    private static SqliteLibraryRepository Repository()
    {
        if (s_repository is null)
        {
            Directory.CreateDirectory(s_scratch);
            string db = Path.Join(s_scratch, "library.db");
            File.Delete(db);
            s_repository = new SqliteLibraryRepository(db);
            Require(s_repository.InitializeAsync(default).AsTask().GetAwaiter().GetResult().IsSuccess, "no se pudo crear la base de datos");
        }

        return s_repository;
    }

    private static void Search(string text)
    {
        // Lanza SqliteException si el texto del usuario rompe la sintaxis de FTS5.
        _ = Repository().CountTracksAsync(new TrackQuery { SearchText = text }, default).AsTask().GetAwaiter().GetResult();
    }

    private static void RunSmart(SmartPlaylistDefinition definition)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + DatabasePath());
        connection.Open();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        var sql = new StringBuilder("SELECT t.id FROM tracks t");
        SmartPlaylistQuery.AppendWhere(sql, command, definition, DateTime.UtcNow);
        SmartPlaylistQuery.AppendOrderAndLimit(sql, command, definition);
#pragma warning disable CA2100 // El texto sale de listas blancas; los valores son parámetros.
        command.CommandText = sql.ToString();
#pragma warning restore CA2100
        using Microsoft.Data.Sqlite.SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
        }
    }

    private static string DatabasePath()
    {
        Repository();
        return Path.Join(s_scratch, "library.db");
    }
}
