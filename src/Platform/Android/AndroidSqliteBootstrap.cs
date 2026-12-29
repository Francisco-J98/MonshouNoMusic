using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Carga de <c>libe_sqlite3.so</c> en Android para <c>DllImport("e_sqlite3")</c> de SQLitePCLRaw.
/// <para>
/// La biblioteca viaja en el AAR del plugin (tarea Gradle <c>extractSqliteNatives</c>, paquete oficial
/// <c>SQLitePCLRaw.lib.e_sqlite3.android</c>) y acaba en <c>lib/&lt;abi&gt;/</c> del APK. Godot exporta con
/// <c>extractNativeLibs=false</c>: las .so <b>no</b> se copian a <c>nativeLibraryDir</c>, se cargan desde
/// dentro del APK. La 1.0.0–1.0.3 solo buscaba en <c>nativeLibraryDir</c> y, como último recurso, por
/// nombre; si eso fallaba, SQLite no se abría y la biblioteca quedaba inutilizable en el móvil.
/// </para>
/// Estrategias, en orden (se registra el error de cada una):
/// <list type="number">
/// <item>Por nombre (<c>libe_sqlite3.so</c>): el plugin ya la cargó desde Java con
/// <c>System.loadLibrary</c>, así que el enlazador la devuelve por su soname.</item>
/// <item>Dentro del APK: <c>&lt;apk&gt;!/lib/&lt;abi&gt;/libe_sqlite3.so</c> (formato que admite el enlazador de
/// Android para bibliotecas sin comprimir y alineadas).</item>
/// <item>En <c>nativeLibraryDir</c> (APK instalados con extracción de bibliotecas).</item>
/// </list>
/// </summary>
public static class AndroidSqliteBootstrap
{
    private const string LibraryName = "e_sqlite3";
    private const string FileName = "lib" + LibraryName + ".so";
    private static readonly List<string> s_candidates = [];
    private static int s_installed;
    private static IntPtr s_handle;

    /// <summary>Informe de la última carga (para «Copiar diagnóstico»).</summary>
    public static string Report { get; private set; } = "no instalado";

    public static void Install(string nativeLibraryDirectory, string apkPath, string javaLoadError)
    {
        if (System.Threading.Interlocked.Exchange(ref s_installed, 1) != 0)
        {
            return;
        }

        s_candidates.Add(FileName);
        string abi = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64-v8a",
            Architecture.X64 => "x86_64",
            Architecture.Arm => "armeabi-v7a",
            Architecture.X86 => "x86",
            _ => "arm64-v8a",
        };
        if (!string.IsNullOrEmpty(apkPath))
        {
            s_candidates.Add(apkPath + "!/lib/" + abi + "/" + FileName);
        }

        if (!string.IsNullOrEmpty(nativeLibraryDirectory))
        {
            s_candidates.Add(Path.Join(nativeLibraryDirectory, FileName));
        }

        Report = "Java System.loadLibrary: " + (string.IsNullOrEmpty(javaLoadError) ? "OK" : javaLoadError);
        Assembly provider = typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly;
        try
        {
            NativeLibrary.SetDllImportResolver(provider, Resolve);
        }
        catch (InvalidOperationException)
        {
            // Ya había un resolver registrado: se respeta, pero se precarga igualmente.
        }

        // Carga anticipada: así el diagnóstico refleja el resultado aunque SQLite aún no se haya usado.
        _ = TryLoadAll();
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) =>
        libraryName.Equals(LibraryName, StringComparison.Ordinal) || libraryName.Equals(FileName, StringComparison.Ordinal)
            ? TryLoadAll()
            : IntPtr.Zero;

    private static IntPtr TryLoadAll()
    {
        if (s_handle != IntPtr.Zero)
        {
            return s_handle;
        }

        var report = new StringBuilder(Report);
        foreach (string candidate in s_candidates)
        {
            try
            {
                s_handle = NativeLibrary.Load(candidate);
                report.Append(" | cargada: ").Append(candidate);
                Report = report.ToString();
                Logger.Info(LogCategory.Storage, "SQLite nativo: " + Report);
                return s_handle;
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or ArgumentException)
            {
                report.Append(" | ").Append(candidate).Append(": ").Append(ex.Message);
            }
        }

        Report = report.ToString();
        Logger.Error(LogCategory.Storage, "No se pudo cargar libe_sqlite3.so: " + Report);
        return IntPtr.Zero;
    }
}
