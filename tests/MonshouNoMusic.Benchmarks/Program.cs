using System.Diagnostics;
using System.Globalization;
using System.Text;
using MonshouNoMusic.Audio.Decoding;
using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Primitives;
using MonshouNoMusic.Metadata.Lyrics;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Storage.Playlists;
using MonshouNoMusic.UI.Gestures;
using MonshouNoMusic.UI.Layout;
using MonshouNoMusic.UI.Theming;
using MonshouNoMusic.UI.Virtualization;
using MonshouNoMusic.Utils.Hashing;
using MonshouNoMusic.Utils.Numerics;
using MonshouNoMusic.Utils.Text;

namespace MonshouNoMusic.Benchmarks;

/// <summary>Resultado de una medición.</summary>
internal readonly record struct BenchResult(string Name, string Area, double NsPerOp, double BytesPerOp, int Gen0, bool ZeroGcRequired);

internal static class Program
{
    private static readonly List<BenchResult> s_results = [];
    private static bool s_quick;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        s_quick = args.Contains("--quick");
        string? outPath = null;
        int outIdx = Array.IndexOf(args, "--out");
        if (outIdx >= 0 && outIdx + 1 < args.Length)
        {
            outPath = args[outIdx + 1];
        }

        Console.Error.WriteLine($"Monshou No Music · benchmarks · .NET {Environment.Version} · {Environment.ProcessorCount} CPU · GC servidor={System.Runtime.GCSettings.IsServerGC}");

        RunCore();
        RunAudio();
        RunUi();
        RunText();
        List<string> dbLines = RunDatabase();

        string report = BuildReport(dbLines);
        Console.WriteLine(report);
        if (outPath is not null)
        {
            File.WriteAllText(outPath, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        int violations = s_results.Count(r => r.ZeroGcRequired && r.BytesPerOp > 0);
        Console.Error.WriteLine(violations == 0 ? "OK: 0 violaciones Zero-GC" : $"FALLO: {violations} operaciones Zero-GC asignan memoria");
        return violations == 0 ? 0 : 1;
    }

    /// <summary>
    /// Mide <paramref name="op"/>: calentamiento (JIT por niveles + PGO), luego N iteraciones con
    /// <see cref="GC.GetAllocatedBytesForCurrentThread"/> (precisión de byte) y <see cref="GC.CollectionCount"/>.
    /// </summary>
    private static void Bench(string area, string name, Action op, int iterations, bool zeroGc = true)
    {
        if (s_quick)
        {
            iterations = Math.Max(10, iterations / 10);
        }

        for (int i = 0; i < Math.Max(50, iterations / 5); i++)
        {
            op();
        }

        Thread.Sleep(1); // da tiempo al JIT de nivel 1 en segundo plano
        for (int i = 0; i < Math.Max(50, iterations / 5); i++)
        {
            op();
        }

        // Dos rondas medidas; se informa la de menor asignación (estado estable). Así una asignación
        // perezosa única del runtime (p. ej. el evento de espera que Monitor crea la primera vez que un
        // lock tiene contención) no se confunde con una asignación por operación. Ambas rondas se
        // muestran en la salida de diagnóstico.
        long allocated = long.MaxValue;
        int collections = 0;
        double ns = 0;
        for (int round = 0; round < 2; round++)
        {
            int gen0 = GC.CollectionCount(0);
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++)
            {
                op();
            }

            long end = Stopwatch.GetTimestamp();
            long roundBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            int roundGc = GC.CollectionCount(0) - gen0;
            if (roundBytes > 0)
            {
                Console.Error.WriteLine($"    ronda {round + 1}: {roundBytes} B, {roundGc} gen0");
            }

            if (roundBytes < allocated)
            {
                allocated = roundBytes;
                collections = roundGc;
            }

            ns = (end - start) * 1e9 / Stopwatch.Frequency / iterations;
        }

        s_results.Add(new BenchResult(name, area, ns, (double)allocated / iterations, collections, zeroGc));
        Console.Error.WriteLine($"  {area,-10} {name,-52} {ns,12:F1} ns  {(double)allocated / iterations,8:F1} B/op  ({allocated} B en {iterations} ops)");
    }

    private sealed class NullSink : ILogSink
    {
        public LogLevel MinimumLevel => LogLevel.Trace;

        public void Write(in LogEntry entry)
        {
        }

        public void Flush()
        {
        }
    }

    private sealed class Listener : IEventListener<TrackChangedEvent>
    {
        public int Count;

        public void OnEvent(in TrackChangedEvent e) => Count++;
    }

    private static void RunCore()
    {
        var rb = new RingBuffer<float>(1 << 16);
        float[] block = new float[4096];
        float[] dst = new float[4096];
        Bench("Core", "RingBuffer<float> escribir+leer 4096 muestras", () =>
        {
            rb.Write(block);
            rb.Read(dst);
        }, 50_000);

        Bench("Core", "ValueStringBuilder (stackalloc) texto + int + double", static () =>
        {
            var sb = new ValueStringBuilder(stackalloc char[96]);
            sb.Append("Pista ");
            sb.Append(42);
            sb.Append(" · ");
            sb.Append(3.14159, "F2");
            sb.Dispose();
        }, 500_000);

        var ch = new EventChannel<TrackChangedEvent>();
        var l1 = new Listener();
        var l2 = new Listener();
        ch.Subscribe(l1);
        ch.Subscribe(l2);
        var ev = new TrackChangedEvent(new TrackId(1), new TrackId(2), 0, true);
        Bench("Core", "EventChannel.Publish (2 oyentes, struct in)", () => ch.Publish(in ev), 1_000_000);

        var deferred = new DeferredEventChannel<TrackChangedEvent>(ch, 256);
        Bench("Core", "DeferredEventChannel Enqueue+Dispatch", () =>
        {
            deferred.Enqueue(in ev);
            deferred.Dispatch();
        }, 500_000);

        Logger.Start(LogLevel.Info, 1 << 16, new NullSink());
        try
        {
            int track = 7;
            double pos = 12.5;
            Bench("Core", "Logger.Log interpolado (nivel filtrado)", () => Logger.Log(LogLevel.Debug, LogCategory.Audio, $"pos {pos:F2} track {track}"), 1_000_000);
            Bench("Core", "Logger.Log interpolado (encolado al hilo consumidor)", () => Logger.Log(LogLevel.Info, LogCategory.Audio, $"pos {pos:F2} track {track}"), 200_000);
        }
        finally
        {
            Logger.Shutdown();
        }
    }

    private static void RunAudio()
    {
        float[] buf = new float[4096];
        for (int i = 0; i < buf.Length; i++)
        {
            buf[i] = MathF.Sin(i * 0.01f) * 0.5f;
        }

        Bench("Audio", "AudioMath.ApplyGain + Peak (4096, SIMD)", () =>
        {
            AudioMath.ApplyGain(buf, 1.0001f);
            _ = AudioMath.Peak(buf);
        }, 200_000);

        var rs = new LinearResampler(44100, 48000);
        float[] input = new float[2048];
        float[] output = new float[4096];
        Bench("Audio", "LinearResampler 44.1→48 kHz (1024 frames est.)", () => rs.Process(input.AsSpan(0, 2048), output), 100_000);

        float[] six = new float[6 * 1024];
        float[] stereo = new float[2 * 1024];
        Bench("Audio", "StereoMapper 5.1→estéreo (1024 frames)", () => StereoMapper.ToStereo(six, 6, stereo), 100_000);

        string flacPath = Path.Join(AppContext.BaseDirectory, "Fixtures", "s16.flac");
        byte[] flacBytes = File.ReadAllBytes(flacPath);
        var ms = new MemoryStream(flacBytes, writable: false);
        using var dec = new FlacDecoder();
        dec.Open(ms, leaveOpen: true);
        float[] pcm = new float[4096 * 2];
        Bench("Audio", "FlacDecoder.Read 4096 frames (16 bit estéreo)", () =>
        {
            if (dec.Read(pcm) <= 0)
            {
                dec.SeekToFrame(0);
            }
        }, 20_000);

        Bench("Audio", "FlacDecoder.SeekToFrame aleatorio + Read", () =>
        {
            dec.SeekToFrame((dec.PositionFrames * 7919 + 12345) % Math.Max(1, dec.TotalFrames - 4096));
            dec.Read(pcm.AsSpan(0, 256));
        }, 5_000);
    }

    private static void RunUi()
    {
        byte[] img = new byte[256 * 256 * 4];
        new Random(3).NextBytes(img);
        Bench("UI", "DominantColorExtractor carátula 256×256", () => DominantColorExtractor.Extract(img, 256, 256), 2_000);

        double scroll = 0;
        Bench("UI", "VirtualListMath ClampScroll + VisibleRange (50k filas)", () =>
        {
            scroll = VirtualListMath.ClampScroll(scroll + 37.5, 50_000, 64, 800);
            VirtualListMath.VisibleRange(scroll, 800, 64, 50_000, 2, out _, out _);
        }, 2_000_000);

        var ks = new KineticScroller { Position = 1000 };
        Bench("UI", "KineticScroller.Step (fling + fricción)", () =>
        {
            if (!ks.Step(1 / 120.0, 3_200_000))
            {
                ks.Fling(4000);
            }
        }, 2_000_000);

        var dec = new OrientationDecider();
        float t = 0;
        Bench("UI", "OrientationDecider.Update (gravedad + histéresis)", () =>
        {
            t += 0.01f;
            dec.Update(MathF.Sin(t) * 9.8f, MathF.Cos(t) * 9.8f, 0.3f, false, 1f / 60f);
        }, 2_000_000);

        Bench("UI", "GestureMath.ClassifyRelease", static () => GestureMath.ClassifyRelease(-120, 10, 0.2f, -600, 0), 5_000_000);

        Bench("UI", "ColorMath.EnsureContrast (acento sobre AMOLED)", static () => ColorMath.EnsureContrast(0x3A1F7AFFu, 0x000000FFu), 1_000_000);

        var cache = new DurationLabelCache();
        double sec = 0;
        Bench("UI", "DurationLabelCache.Get (etiqueta de progreso)", () =>
        {
            sec = (sec + 0.37) % 4000;
            _ = cache.Get(sec);
        }, 2_000_000);

        LyricsDocument lrc = LrcFormat.Parse(string.Join('\n', Enumerable.Range(0, 400).Select(i => $"[{i / 60:00}:{i % 60:00}.50]Línea {i}")));
        double lt = 0;
        Bench("UI", "LyricsDocument.FindLineIndex (400 líneas, binaria)", () =>
        {
            lt = (lt + 0.7) % 420;
            _ = lrc.FindLineIndex(lt);
        }, 2_000_000);
    }

    private static void RunText()
    {
        char[] dest = new char[256];
        Bench("Utils", "SearchNormalizer.Normalize(span) con acentos", () => SearchNormalizer.Normalize("Canción Ñandú — ÉXITOS (Remasterizado)", dest), 1_000_000);
        Bench("Utils", "Fnv1a64.Hash ruta de 64 caracteres", static () => Fnv1a64.Hash("/storage/emulated/0/Music/Artista/Álbum (2024)/01 - Canción.flac"), 2_000_000);
        Bench("Utils", "PathSanitizer.TrySanitizeFileName (stackalloc)", static () =>
        {
            Span<char> d = stackalloc char[255];
            PathSanitizer.TrySanitizeFileName("  Mi:canción*nueva?  ", d, out _);
        }, 1_000_000);
        Bench("Utils", "TimeFormatter.Format (span)", static () =>
        {
            Span<char> d = stackalloc char[16];
            TimeFormatter.TryFormat(3723.4, d, out _);
        }, 2_000_000);
    }

    private static List<string> RunDatabase()
    {
        var lines = new List<string>();
        string dir = Path.Join(Path.GetTempPath(), "mnm-bench-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            int count = s_quick ? 10_000 : 50_000;
            var repo = new SqliteLibraryRepository(Path.Join(dir, "bench.db"));
            repo.InitializeAsync(default).AsTask().GetAwaiter().GetResult();
            string[] words = ["amor", "noche", "fuego", "luna", "camino", "rock", "blues", "tiempo", "ciudad", "mar", "sol", "sueño"];
            var rnd = new Random(42);
            var tracks = new List<Track>(count);
            for (int i = 0; i < count; i++)
            {
                tracks.Add(new Track
                {
                    Id = TrackId.None,
                    Location = StorageLocation.FromPath($"/music/a{i % 500}/t{i}.flac"),
                    Metadata = TrackMetadata.Empty with { Title = $"{words[rnd.Next(12)]} {words[rnd.Next(12)]} {i}", Artist = $"Artista {i % 900}", Album = $"Álbum {i % 4000}", Genre = words[i % 12], Year = 1960 + (i % 60) },
                    Audio = new AudioProperties(AudioFormat.Flac, TimeSpan.FromSeconds(200), 44100, 2, 16, 900),
                    FileSizeBytes = 1000 + i,
                    FileModifiedUtc = DateTime.UtcNow,
                    DateAddedUtc = DateTime.UtcNow,
                });
            }

            long Ms(Func<Task> f)
            {
                long s = Stopwatch.GetTimestamp();
                f().GetAwaiter().GetResult();
                return (long)Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            }

            var page = new TrackId[100];
            long tInsert = Ms(async () => await repo.UpsertTracksAsync(tracks, default));
            Ms(async () => await repo.CountTracksAsync(TrackQuery.All with { SearchText = "x" }, default));
            long tSearch = Ms(async () =>
            {
                await repo.CountTracksAsync(TrackQuery.All with { SearchText = "luna fue" }, default);
                await repo.QueryTrackIdsAsync(TrackQuery.All with { SearchText = "luna fue" }, 0, page, default);
            });
            long tPage = Ms(async () => await repo.QueryTrackIdsAsync(TrackQuery.All with { SortBy = TrackField.Artist }, count / 2, page, default));
            long tGroups = Ms(async () => await repo.GetGroupsAsync(LibraryGroupKind.Album, null, default));
            var pl = new SqlitePlaylistRepository(repo, null);
            long tSmart = Ms(async () => await pl.CreateAsync("Rock", PlaylistKind.Smart, new SmartPlaylistDefinition
            {
                Rules = [new SmartPlaylistRule(TrackField.Genre, SmartRuleOperator.Equals, "rock"), new SmartPlaylistRule(TrackField.Year, SmartRuleOperator.GreaterThan, "1979")],
                SortBy = TrackField.Artist,
            }, default));
            long tSig = Ms(async () => await repo.GetFileSignaturesAsync(default));
            lines.Add($"| Insertar {count:N0} pistas (lotes, WAL) | {tInsert} ms |");
            lines.Add($"| Búsqueda FTS5 por prefijo «luna fue» (conteo + página) | {tSearch} ms |");
            lines.Add($"| Página de 100 a mitad de la lista, orden por artista | {tPage} ms |");
            lines.Add($"| Agrupar álbumes (vista Álbumes) | {tGroups} ms |");
            lines.Add($"| Crear lista inteligente (2 reglas) + estadísticas | {tSmart} ms |");
            lines.Add($"| Firmas de ficheros para escaneo incremental | {tSig} ms |");
            foreach (string l in lines)
            {
                Console.Error.WriteLine("  DB " + l);
            }

            repo.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }

        return lines;
    }

    private static string BuildReport(List<string> dbLines)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Hot-paths (Zero-GC)");
        sb.AppendLine();
        sb.AppendLine("| Área | Operación | ns/op | Bytes/op | GC gen0 | Zero-GC |");
        sb.AppendLine("|---|---|---:|---:|---:|:---:|");
        foreach (BenchResult r in s_results)
        {
            string verdict = !r.ZeroGcRequired ? "n/a" : r.BytesPerOp == 0 ? "✅" : "❌";
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {r.Area} | {r.Name} | {r.NsPerOp:F1} | {r.BytesPerOp:F1} | {r.Gen0} | {verdict} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Base de datos (SQLite WAL + FTS5)");
        sb.AppendLine();
        sb.AppendLine("| Operación | Tiempo |");
        sb.AppendLine("|---|---:|");
        foreach (string l in dbLines)
        {
            sb.AppendLine(l);
        }

        return sb.ToString();
    }
}
