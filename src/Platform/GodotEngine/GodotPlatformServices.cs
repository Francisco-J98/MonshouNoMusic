using System;
using System.IO;
using Godot;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Platform.Abstractions;

namespace MonshouNoMusic.Platform.GodotEngine;

/// <summary>
/// Implementación de <see cref="IPlatformServices"/> sobre las APIs de Godot.
/// Debe construirse en el hilo principal (consulta <see cref="DisplayServer"/>).
/// </summary>
public sealed class GodotPlatformServices : IPlatformServices
{
    private readonly GodotObject? _androidPlugin;

    public GodotPlatformServices()
    {
        PlatformKind kind = PlatformDetector.FromGodotOsName(OS.GetName());
        Kind = kind == PlatformKind.Unknown ? PlatformDetector.Current : kind;

        DataDirectory = EnsureDirectory(OS.GetUserDataDir());
        string cache = OS.GetCacheDir();
        CacheDirectory = EnsureDirectory(string.IsNullOrEmpty(cache) ? Path.Combine(DataDirectory, "cache") : Path.Combine(cache, "MonshouNoMusic"));
        LogDirectory = EnsureDirectory(Path.Combine(DataDirectory, "logs"));

        if (Kind == PlatformKind.Android && Engine.HasSingleton(AndroidPluginContract.SingletonName))
        {
            _androidPlugin = Engine.GetSingleton(AndroidPluginContract.SingletonName);
        }

        AndroidApiLevel = ReadAndroidApiLevel();
        MobilePreviewDensity = ReadMobilePreview();
        DisplayScale = MobilePreviewDensity > 0f ? MobilePreviewDensity : ReadDisplayScale();
    }

    /// <summary>
    /// Vista previa móvil en escritorio (solo pruebas de UI): <c>godot --path . -- --mobile-preview=2.75</c>.
    /// Activa la interfaz táctil (layouts de teléfono, sin multipanel en apaisado estrecho) con la densidad
    /// indicada, sin tocar almacenamiento ni plugins. 0 si no está activa.
    /// </summary>
    public float MobilePreviewDensity { get; }

    public PlatformKind Kind { get; }

    public bool IsMobile => Kind == PlatformKind.Android || MobilePreviewDensity > 0f;

    public bool IsDesktop => !IsMobile && Kind is PlatformKind.Windows or PlatformKind.Linux or PlatformKind.MacOS;

    public string DataDirectory { get; }

    public string CacheDirectory { get; }

    public string LogDirectory { get; }

    public int AndroidApiLevel { get; }

    public float DisplayScale { get; }

    /// <summary>Indica si el plugin nativo Android está cargado.</summary>
    public bool HasAndroidPlugin => _androidPlugin is not null;

    /// <summary>Singleton del plugin Android (null en desktop o si no está instalado).</summary>
    public GodotObject? AndroidPlugin => _androidPlugin;

    public bool MoveToBackground()
    {
        // HasMethod: un APK montado con un plugin anterior a la 1.0.8 no tiene el método.
        if (_androidPlugin is null || !_androidPlugin.HasMethod(AndroidPluginContract.Methods.MoveTaskToBack))
        {
            return false;
        }

        return _androidPlugin.Call(AndroidPluginContract.Methods.MoveTaskToBack).AsBool();
    }

    public void OpenAppSettings()
    {
        if (_androidPlugin is not null)
        {
            _androidPlugin.Call(AndroidPluginContract.Methods.OpenAppSettings);
            return;
        }

        if (IsDesktop)
        {
            // En desktop no hay pantalla de permisos por app: se abre la carpeta de datos.
            OS.ShellOpen(DataDirectory);
        }
    }

    private float ReadMobilePreview()
    {
        if (Kind == PlatformKind.Android)
        {
            return 0f;
        }

        foreach (string arg in OS.GetCmdlineUserArgs())
        {
            if (arg == "--mobile-preview")
            {
                return 2.75f;
            }

            if (arg.StartsWith("--mobile-preview=", StringComparison.Ordinal) &&
                float.TryParse(arg.AsSpan("--mobile-preview=".Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float density) &&
                density is > 0.5f and <= 4f)
            {
                return density;
            }
        }

        return 0f;
    }

    private int ReadAndroidApiLevel()
    {
        if (_androidPlugin is null)
        {
            return 0;
        }

        Variant v = _androidPlugin.Call(AndroidPluginContract.Methods.GetApiLevel);
        return v.VariantType == Variant.Type.Int ? v.AsInt32() : 0;
    }

    private float ReadDisplayScale()
    {
        if (_androidPlugin is not null)
        {
            Variant v = _androidPlugin.Call(AndroidPluginContract.Methods.GetDisplayDensity);
            if (v.VariantType == Variant.Type.Float && v.AsSingle() > 0f)
            {
                return v.AsSingle();
            }
        }

        if (IsMobile)
        {
            // Fallback: dp = 160 dpi de referencia.
            int dpi = DisplayServer.ScreenGetDpi();
            return dpi > 0 ? Math.Max(1f, dpi / 160f) : 1f;
        }

        float scale = DisplayServer.ScreenGetScale();
        return scale > 0f ? scale : 1f;
    }

    private static string EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
