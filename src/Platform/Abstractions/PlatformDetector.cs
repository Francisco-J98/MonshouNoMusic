using System;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Platform.Abstractions;

/// <summary>Detección de plataforma con APIs de .NET (sin depender de Godot).</summary>
public static class PlatformDetector
{
    public static PlatformKind Current { get; } = Detect();

    public static bool IsMobile => Current == PlatformKind.Android;

    public static bool IsDesktop => Current is PlatformKind.Windows or PlatformKind.Linux or PlatformKind.MacOS;

    private static PlatformKind Detect()
    {
        if (OperatingSystem.IsAndroid())
        {
            return PlatformKind.Android;
        }

        if (OperatingSystem.IsWindows())
        {
            return PlatformKind.Windows;
        }

        if (OperatingSystem.IsMacOS())
        {
            return PlatformKind.MacOS;
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            return PlatformKind.Linux;
        }

        return PlatformKind.Unknown;
    }

    /// <summary>Mapea el nombre devuelto por <c>OS.GetName()</c> de Godot.</summary>
    public static PlatformKind FromGodotOsName(ReadOnlySpan<char> name) => name switch
    {
        "Windows" => PlatformKind.Windows,
        "macOS" => PlatformKind.MacOS,
        "Linux" or "FreeBSD" or "NetBSD" or "OpenBSD" or "BSD" => PlatformKind.Linux,
        "Android" => PlatformKind.Android,
        _ => PlatformKind.Unknown,
    };
}
