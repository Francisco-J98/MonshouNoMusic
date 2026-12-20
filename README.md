# Monshou No Music 1.0.7 — Reproductor de música offline (Godot 4.8 .NET)

Proyecto Godot 4.8 (.NET 10, C# 14) con renderer **Compatibility** (`gl_compatibility`) para
Windows, Linux, macOS y Android.

## Requisitos

- Godot 4.8 **.NET** (`Godot_v4.8-stable_mono_*`).
- .NET SDK 10.0.1xx.
- Android (opcional): Android SDK 36 y JDK 17+ para recompilar el plugin.

## Abrir y ejecutar

```bash
dotnet build            # compila el ensamblado (Godot también lo hace al pulsar Play)
godot --path .          # o abrir project.godot desde el editor
```

La escena principal (`scenes/Main.tscn`) es el shell adaptativo de la Fase 4 (biblioteca,
reproductor, cola, letras, visualizador, ecualizador, playlists, ajustes). El autoload
`AppBootstrap` inicializa logger, plataforma y servicios (audio, biblioteca, sesión multimedia).
Desktop: atajos `Espacio`, `Ctrl+←/→`, `Mayús+←/→`, `F11`; arrastra carpetas a la ventana para añadirlas.

Prueba de extremo a extremo sin UI (escanea la carpeta Música y reproduce la biblioteca):

```bash
godot --headless res://scenes/Diagnostics/AudioSmokeTest.tscn      # código de salida 0 = OK
godot --headless res://scenes/Diagnostics/MetadataSmokeTest.tscn   # Fase 3 (escribe solo en copias)
godot --headless res://scenes/Diagnostics/UiSmokeTest.tscn         # Fase 4/5 (layouts, temas, lista 200k Zero-GC, gestos sintéticos)
godot --headless res://scenes/Diagnostics/UiClickTest.tscn         # 1.0.1 (la app real manejada con clics)
```

## Pruebas y benchmarks

```bash
dotnet test tests/MonshouNoMusic.Tests -c Release                   # 216 pruebas (unitarias, fuzzing, seguridad)
dotnet run -c Release --project tests/MonshouNoMusic.Benchmarks     # 23 hot-paths; sale con 1 si alguno asigna memoria
```

## Exportar

`export_presets.cfg` incluye **Windows Desktop**, **Linux**, **macOS** (universal), **Android APK**
y **Android AAB**. Requiere las plantillas `4.8.stable.mono`.

```bash
dotnet build -c ExportRelease && godot --headless --path . --import
godot --headless --path . --export-release "Linux" build/linux/MonshouNoMusic.x86_64
godot --headless --path . --install-android-build-template --export-release "Android AAB" build/android/MonshouNoMusic.aab
```

Firma, keystore por variables de entorno y CI: `docs/FASE_5_PRODUCCION.md` §8–9.

### Android

El plugin nativo (Kotlin, plugin v2) está en `android-plugin/` y sus AAR precompilados en
`addons/MonshouNoMusicAndroid/bin/`. Los presets Android ya usan Gradle (obligatorio para el
plugin). Detalles en `docs/FASE_2_AUDIO_Y_PLATFORM.md` §6.

## Estado por fases

| Fase | Contenido | Estado |
|------|-----------|--------|
| 1 | Arquitectura, primitivas Zero-GC, contratos, utilidades | Entregada |
| 2 | Audio, SQLite, escáner, plugin Android | Entregada |
| 3 | Metadatos, carátulas, letras, playlists | Entregada |
| 4 | UI adaptativa, temas, gestos y rotación | Entregada |
| 5 | QA, seguridad, benchmarks Zero-GC, presets de exportación y CI | Entregada |

Documentación técnica: [`docs/FASE_1_ARQUITECTURA.md`](docs/FASE_1_ARQUITECTURA.md) ·
[`docs/FASE_2_AUDIO_Y_PLATFORM.md`](docs/FASE_2_AUDIO_Y_PLATFORM.md) ·
[`docs/FASE_3_METADATOS_Y_PLAYLISTS.md`](docs/FASE_3_METADATOS_Y_PLAYLISTS.md) ·
[`docs/FASE_4_UI_UX.md`](docs/FASE_4_UI_UX.md) (capturas en `docs/capturas/`) ·
[`docs/FASE_5_PRODUCCION.md`](docs/FASE_5_PRODUCCION.md).

**Manual técnico definitivo:** [`docs/MANUAL_TECNICO.md`](docs/MANUAL_TECNICO.md).
