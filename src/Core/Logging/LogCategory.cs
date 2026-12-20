namespace MonshouNoMusic.Core.Logging;

/// <summary>
/// Categorías de log predefinidas como enum (sin strings en el hot-path).
/// </summary>
public enum LogCategory : byte
{
    General = 0,
    Audio = 1,
    Decoder = 2,
    Dsp = 3,
    Storage = 4,
    Scanner = 5,
    Database = 6,
    Metadata = 7,
    Artwork = 8,
    Playlist = 9,
    Platform = 10,
    Android = 11,
    Desktop = 12,
    UI = 13,
    Theme = 14,
    Input = 15,
}

/// <summary>Nombres estáticos de categoría (literales internados: sin asignación).</summary>
public static class LogCategoryNames
{
    public static string Get(LogCategory category) => category switch
    {
        LogCategory.General => "General",
        LogCategory.Audio => "Audio",
        LogCategory.Decoder => "Decoder",
        LogCategory.Dsp => "DSP",
        LogCategory.Storage => "Storage",
        LogCategory.Scanner => "Scanner",
        LogCategory.Database => "Database",
        LogCategory.Metadata => "Metadata",
        LogCategory.Artwork => "Artwork",
        LogCategory.Playlist => "Playlist",
        LogCategory.Platform => "Platform",
        LogCategory.Android => "Android",
        LogCategory.Desktop => "Desktop",
        LogCategory.UI => "UI",
        LogCategory.Theme => "Theme",
        LogCategory.Input => "Input",
        _ => "Unknown",
    };

    public static string Get(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Info => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "---",
    };
}
