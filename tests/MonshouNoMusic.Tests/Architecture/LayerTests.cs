using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Storage.Database;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Tests.Architecture;

/// <summary>
/// Vigila la separación en capas. El compilador ya impide usar Godot en Core, Utils, Storage y Metadata; estas
/// pruebas fallan si alguien añade una referencia de proyecto o paquete que no toca, y cubren lo que el
/// compilador no ve: que Audio, Platform y UI, que comparten proyecto, no se usen entre sí a escondidas.
/// Reglas: docs/ARQUITECTURA_CAPAS.md.
/// </summary>
public sealed class LayerTests
{
    [Theory]
    [InlineData("Core", "")]
    [InlineData("Utils", "MonshouNoMusic.Core")]
    [InlineData("Storage", "MonshouNoMusic.Core;MonshouNoMusic.Utils;Microsoft.Data.Sqlite")]
    [InlineData("Metadata", "MonshouNoMusic.Core;MonshouNoMusic.Utils")]
    public void EngineFreeLayer_OnlyReferencesAllowedAssemblies(string layer, string allowed)
    {
        Assembly assembly = layer switch
        {
            "Core" => typeof(Track).Assembly,
            "Utils" => typeof(AtomicFile).Assembly,
            "Storage" => typeof(SqliteLibraryRepository).Assembly,
            _ => typeof(BasicMetadataReader).Assembly,
        };
        Assert.Equal("MonshouNoMusic." + layer, assembly.GetName().Name);

        string[] allowedNames = allowed.Split(';', StringSplitOptions.RemoveEmptyEntries);
        string[] unexpected = [.. assembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            // netstandard: lo añade la medición de cobertura (coverlet) al instrumentar el ensamblado.
            .Where(n => n != "netstandard" && !n.StartsWith("System.", StringComparison.Ordinal) && !allowedNames.Contains(n))];
        Assert.Empty(unexpected);
    }

    /// <summary>El proyecto, y no solo el ensamblado: el compilador omite las referencias que nadie usa todavía.</summary>
    [Theory]
    [InlineData("Core", "")]
    [InlineData("Utils", "MonshouNoMusic.Core")]
    [InlineData("Storage", "MonshouNoMusic.Core;MonshouNoMusic.Utils;Microsoft.Data.Sqlite")]
    [InlineData("Metadata", "MonshouNoMusic.Core;MonshouNoMusic.Utils")]
    public void EngineFreeLayer_ProjectDeclaresOnlyAllowedReferences(string layer, string allowed)
    {
        string project = File.ReadAllText(Path.Join(SourceRoot, layer, $"MonshouNoMusic.{layer}.csproj"));
        Assert.Contains("<Project Sdk=\"Microsoft.NET.Sdk\">", project, StringComparison.Ordinal);
        string[] declared = [.. Regex.Matches(project, "<(?:Project|Package)Reference Include=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .Select(v => v.EndsWith(".csproj", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(v) : v)
            .Order(StringComparer.Ordinal)];
        Assert.Equal(allowed.Split(';', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), declared);
    }

    /// <summary>
    /// Capas que siguen en el proyecto Godot. <c>UI/Diagnostics</c> son pruebas dentro del motor y <c>MainShell</c>
    /// es el único punto que enlaza la escena principal con el arranque (<c>AppBootstrap</c>).
    /// </summary>
    [Theory]
    [InlineData("UI", "Audio|Metadata|Storage|Platform|App")]
    [InlineData("Audio", "UI|Metadata|Storage|Platform|App")]
    [InlineData("Platform", "UI|Audio|Storage|App")]
    public void EngineLayer_DoesNotUseForbiddenLayers(string layer, string forbidden)
    {
        // Sin comentarios: la documentación sí puede nombrar otras capas.
        var usage = new Regex($@"\bMonshouNoMusic\.({forbidden})\b|\bAppBootstrap\b");
        string root = Path.Join(SourceRoot, layer);
        var offenders = new List<string>();
        int files = 0;
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("Diagnostics/", StringComparison.Ordinal) || (layer == "UI" && relative == "Shell/MainShell.cs"))
            {
                continue;
            }

            files++;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i].Split("//", 2)[0];
                if (usage.IsMatch(code))
                {
                    offenders.Add($"{layer}/{relative}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.NotEqual(0, files);
        Assert.Empty(offenders);
    }

    private static string SourceRoot { get; } = FindSourceRoot();

    private static string FindSourceRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Join(Path.GetDirectoryName(thisFile), "..", "..", "..", "src"));
}
