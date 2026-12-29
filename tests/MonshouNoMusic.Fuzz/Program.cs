using System.Text.Json;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.FuzzTargets;
using SharpFuzz;

// fuzz <objetivo>                       bucle de AFL++ (entrada por stdin)
// replay <objetivo> <ficheros...>       ejecuta entradas guardadas y muestra los fallos
// pcm <directorio>                      stdin: un FLAC por línea; escribe <directorio>/<nombre>.f32 y JSON por línea
// tags                                  stdin: un fichero por línea; JSON por línea
// write                                 stdin: JSON por línea {input, output, tags, art}
// restamp <directorio>                  stdin: un FLAC por línea; corrige sus CRC en <directorio>
if (args.Length == 0)
{
    Console.Error.WriteLine("uso: fuzz|replay|pcm|tags|write|restamp ... (ver docs/PRUEBAS_AVANZADAS.md)");
    return 2;
}

switch (args[0])
{
    case "fuzz":
    {
        // Targets está instrumentada: no se puede tocar hasta que SharpFuzz abre la memoria compartida de AFL++.
        Fuzzer.OutOfProcess.Run(stream =>
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Targets.All[args[1]](copy.ToArray());
        });
        return 0;
    }

    case "replay":
    {
        int failures = 0;
        foreach (string file in args.Skip(2))
        {
            try
            {
                Targets.All[args[1]](File.ReadAllBytes(file));
            }
            catch (Exception ex)
            {
                failures++;
                string where = ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(" in ", StringComparison.Ordinal))?.Trim() ?? string.Empty;
                Console.WriteLine($"{Path.GetFileName(file)}\t{ex.GetType().Name}: {ex.Message}\t{where}");
            }
        }

        Console.WriteLine($"{args.Length - 2} entradas, {failures} fallos");
        return failures == 0 ? 0 : 1;
    }

    case "pcm":
        ForEachLine(line => Dump.Pcm(line, Path.Join(args[1], Path.GetFileName(line) + ".f32")));
        return 0;
    case "tags":
        ForEachLine(Dump.Tags);
        return 0;
    case "write":
        ForEachLine(line =>
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement e = doc.RootElement;
            string? art = e.TryGetProperty("art", out JsonElement a) ? a.GetString() : null;
            return Dump.Write(
                e.GetProperty("input").GetString()!,
                e.GetProperty("output").GetString()!,
                e.GetProperty("tags").Deserialize<TrackMetadata>()!,
                art is null ? null : File.ReadAllBytes(art));
        });
        return 0;
    case "restamp":
        ForEachLine(line => Dump.Restamp(line, Path.Join(args[1], Path.GetFileName(line))) ? line : string.Empty);
        return 0;
    default:
        Console.Error.WriteLine("orden desconocida: " + args[0]);
        return 2;
}

static void ForEachLine(Func<string, string> action)
{
    while (Console.ReadLine() is { } line)
    {
        string result = action(line);
        if (result.Length > 0)
        {
            Console.WriteLine(result);
        }
    }
}
