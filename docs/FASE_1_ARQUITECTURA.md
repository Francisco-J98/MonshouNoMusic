# FASE 1 — Arquitectura base y núcleo Zero-GC

**Entregable:** `Fase1_Core_Architecture.zip`
**Motor:** Godot 4.8 .NET (`Godot.NET.Sdk/4.8.0`) · **Runtime:** .NET 10 (`net10.0`) · **Lenguaje:** C# 14
**Renderer:** Compatibility (`gl_compatibility`, OpenGL 3.3 / GLES 3)

> **Revisado para la 1.1.1.** La arquitectura y las reglas de dependencia siguen vigentes. Este documento describe el punto de
> partida: el árbol de §3 y la verificación de §2 son los de la Fase 1. Desde entonces se han implementado todas las capas y
> han cambiado estos puntos:
>
> - La escena principal es `MainShell` (Fase 4). `BootDiagnosticsView` queda en `scenes/Diagnostics/`.
> - Contratos añadidos: `IPlaybackSpeedControl`, `IMetadataEditor`, `IArtworkInvalidator`, `IArtworkSource`,
>   `IPlatformFileGateway` e `IAudioEngineListener`.
> - `project.godot` activa el sensor de gravedad (`input_devices/sensors/enable_gravity`), que Godot trae apagado (1.0.2).
> - Los servicios se resuelven en `_Ready`, nunca en `_EnterTree` (1.0.1).
> - Desde la 1.1.4, `Core`, `Utils`, `Storage` y `Metadata` son proyectos de C# propios sin Godot y las reglas de §3.1 las
>   comprueban el compilador y las pruebas. Las reglas vigentes están en [`ARQUITECTURA_CAPAS.md`](ARQUITECTURA_CAPAS.md).
> - El bombeo de audio corre en un hilo propio, no en `_Process` como se preveía en §5.1.
>
> Estado actual: [`MANUAL_TECNICO.md`](MANUAL_TECNICO.md).

---

## 1. Objetivo de la fase

Dejar un proyecto Godot 4.8 .NET que compila y arranca, con:

1. La estructura de capas definitiva (`Core`, `Audio`, `Storage`, `Metadata`, `Platform`, `UI`, `Utils`).
2. Las primitivas de memoria Zero-GC que usarán los hot-paths de las fases 2–4.
3. Los contratos (interfaces) de todos los subsistemas, para que cada fase implemente contra una API cerrada.
4. Utilidades reutilizables (saneado de rutas, escritura atómica, detección de formato, matemáticas de audio…).
5. Un composition root (`AppBootstrap`) con logger, plataforma, eventos y registro de servicios.

## 2. Verificación realizada

| Comprobación | Resultado |
|---|---|
| `Godot.NET.Sdk` 4.8.0 publicado en NuGet; `GodotSharp` 4.8.0 trae `lib/net10.0` | Confirmado |
| `dotnet build` Debug y ExportRelease (.NET SDK 10.0.116) | 0 errores, 0 warnings (con `AnalysisLevel=latest-recommended`) |
| 33 pruebas funcionales y de asignaciones (`GC.GetAllocatedBytesForCurrentThread`) sobre `Core` + `Utils` | 33/33 OK en Release **y** en Debug sin optimizar |
| RingBuffer SPSC: 2.000.000 elementos entre dos hilos | Orden íntegro, sin pérdidas |
| Arranque real con Godot `v4.8.stable.mono.official` en modo headless | Autoload, escena, logger de fichero y renderer `gl_compatibility` operativos |

Salida real del arranque:

```
Godot Engine v4.8.stable.mono.official.6b1d9928d
2026-12-18 15:42:23.213Z [INF] [General] #1 Arranque: plataforma=Linux, api=0, escala=1.00, temporales huérfanos=0
2026-12-18 15:42:23.238Z [INF] [General] #1 Motor: Godot 4.8-stable (official) · .NET 10.0.16 · renderer=gl_compatibility
2026-12-18 15:42:24.073Z [INF] [General] #1 Apagado ordenado.
```

APIs de Godot 4.8 verificadas por reflexión sobre `GodotSharp.dll` 4.8.0 (se usarán en fases 2 y 4):

- `DisplayServer.OrientationChanged` (evento) con delegado `(DisplayServer.SensorOrientation orientation)`.
- `DisplayServer.SensorOrientation` = `{ Undefined, Portrait, Landscape }`.
- `DisplayServer.ScreenOrientation` = `{ Landscape, Portrait, ReverseLandscape, ReversePortrait, SensorLandscape, SensorPortrait, Sensor }`.
- `DisplayServer.GetDisplaySafeArea()` → `Rect2I`, `DisplayServer.GetDisplayCutouts()` → `Array<Rect2>`.
- `DisplayServer.IsDarkMode()`, `Input.GetGravity()` → `Vector3`.
- `Node.NotificationOsMemoryWarning`, `NotificationApplicationPaused/Resumed`, `NotificationWMCloseRequest`, `NotificationCrash`.

> **Choque de nombres en Godot 4.8:** existen `Godot.Logger` y `Godot.Environment`. En los ficheros que
> importan `using Godot;` se añaden alias explícitos:
> `using Logger = MonshouNoMusic.Core.Logging.Logger;` y `using Environment = System.Environment;`.

## 3. Estructura del proyecto

```
MonshouNoMusic/
├── project.godot              Configuración del motor (gl_compatibility, autoload, orientación)
├── MonshouNoMusic.csproj         Godot.NET.Sdk/4.8.0 · net10.0 · C# 14 · Nullable · unsafe
├── MonshouNoMusic.sln
├── icon.svg
├── README.md
├── .editorconfig / .gitignore / .gitattributes
├── scenes/
│   └── Main.tscn              Escena principal (diagnóstico de arranque en Fase 1)
├── docs/
│   └── FASE_1_ARQUITECTURA.md
└── src/
    ├── App/                   Composition root (autoload AppBootstrap)
    ├── Core/                  Sin dependencias de Godot
    │   ├── Primitives/        RingBuffer<T>, ObjectPool<T>, ConcurrentObjectPool<T>, ValueStringBuilder, FixedText256
    │   ├── Logging/           Logger Zero-GC, LogEntry, sinks, handler interpolado
    │   ├── Events/            EventChannel<T>, DeferredEventChannel<T>, eventos struct
    │   ├── Domain/            Entidades y enums (Track, Playlist, AudioSettings…)
    │   ├── Results/           Result, Result<T>, ErrorCode, operaciones de fichero
    │   ├── Contracts/         Interfaces por subsistema (Audio, Storage, Metadata, Platform, UI)
    │   └── Services/          ServiceRegistry, AppEventHub
    ├── Audio/                 (Fase 2)
    ├── Storage/               (Fase 2)
    ├── Metadata/              (Fase 3)
    ├── Platform/
    │   ├── Abstractions/      PlatformDetector, AndroidPluginContract
    │   └── GodotEngine/       GodotPlatformServices, GodotLogSink, GodotMainThreadDispatcher
    ├── UI/
    │   └── Diagnostics/       BootDiagnosticsView
    └── Utils/
        ├── Text/              PathSanitizer, TimeFormatter, DurationLabelCache, SearchNormalizer
        ├── IO/                AtomicFile, AudioFormatSniffer, SafeFileProbe, PathUtils
        ├── Numerics/          AudioMath (dB, crossfade, ReplayGain, SIMD)
        ├── Memory/            PooledBuffer<T>
        ├── Hashing/           Fnv1a64
        ├── Time/              MonotonicClock, RateLimiter
        └── Diagnostics/       AllocationProbe, ThrowHelper
```

### 3.1 Reglas de dependencia

```
UI ──► Audio, Storage, Metadata, Platform ──► Core ◄── Utils
                          │                    ▲
                          └────────► Utils ────┘
```

- **Core** no referencia `Godot`. Así se puede testear en una consola .NET normal (como se hizo en esta fase) y la Fase 5 puede ejecutar la suite sin el motor.
- **Utils** solo depende de `Core` (tipos `Result`, `AudioFormat`).
- Los tipos de Godot (`ImageTexture`, `Node`…) aparecen solo en `Platform/GodotEngine`, `App`, `UI` y en las implementaciones de `Audio`. Cuando un contrato de `Core` necesita un tipo de Godot, se hace genérico (`IArtworkCache<TTexture>`, `IVirtualListDataSource<TRow>`).
- El namespace `MonshouNoMusic.Platform.GodotEngine` evita ocultar el namespace global `Godot`.

## 4. Configuración

### 4.1 `MonshouNoMusic.csproj`

| Propiedad | Valor | Motivo |
|---|---|---|
| `Sdk` | `Godot.NET.Sdk/4.8.0` | SDK oficial de Godot 4.8 |
| `TargetFramework` | `net10.0` | .NET 10 LTS |
| `LangVersion` | `14.0` | C# 14 |
| `Nullable` | `enable` + `WarningsAsErrors=nullable` | Null-safety obligatoria |
| `AllowUnsafeBlocks` | `true` | `stackalloc`, `InlineArray`, `MemoryMarshal` |
| `ServerGarbageCollection` | `false` | GC de estación de trabajo: pausas cortas |
| `ConcurrentGarbageCollection` | `true` | GC en segundo plano |
| `TieredPGO` | `true` | Optimización guiada por perfil dinámico |
| `AnalysisLevel` | `latest-recommended` | Analizadores CA activos (0 warnings) |

### 4.2 `project.godot`

| Clave | Valor | Motivo |
|---|---|---|
| `rendering/renderer/rendering_method` (+ `.mobile`) | `gl_compatibility` | Menor consumo en Android, arranque rápido, máxima compatibilidad |
| `application/run/low_processor_mode` | `true` | Solo redibuja cuando hay cambios (batería) |
| `audio/driver/enable_input` | `false` | No se usa micrófono: no se piden permisos de grabación |
| `audio/driver/output_latency` | `30` ms | Equilibrio latencia/estabilidad en Android |
| `display/window/handheld/orientation` | `6` (Sensor) | Rotación libre; la app la restringe en Fase 4 con `ScreenSetOrientation` |
| `display/window/stretch/mode` | `canvas_items` + `aspect=expand` | UI nítida y adaptable a cualquier relación de aspecto |
| `physics/common/physics_ticks_per_second` | `30` | No hay física: se reduce el coste |
| `input_devices/pointing/emulate_mouse_from_touch` | `true` | Controles estándar responden al tacto |
| `autoload/AppBootstrap` | `*res://src/App/AppBootstrap.cs` | Composition root antes de cualquier escena |

## 5. Primitivas Zero-GC (`src/Core/Primitives`)

### 5.1 `RingBuffer<T>` — SPSC lock-free

- Capacidad redondeada a potencia de 2; índices con máscara (`& _mask`), sin módulo.
- Cursores `long` monotónicos de lectura/escritura publicados con `Volatile.Read/Write` (semántica acquire/release).
- Los cursores viven en `RingBufferCursors` con `StructLayout(Explicit)` y 64 bytes de separación para evitar *false sharing*. Está fuera de la clase genérica porque **el CLR no permite layout explícito en tipos genéricos**; la prueba de carga lo detectó con un `TypeLoadException` y se corrigió.
- `Write(ReadOnlySpan<T>)` y `Read(Span<T>)` copian en dos tramos como máximo (`Span.CopyTo`, vectorizado).
- Si `T` contiene referencias, las posiciones consumidas se limpian para no retener objetos.
- **Uso previsto (Fase 2):** hilo decodificador FLAC → `RingBuffer<float>` → `AudioStreamGeneratorPlayback.PushBuffer` en `_Process`.

### 5.2 `ObjectPool<T>` / `ConcurrentObjectPool<T>`

- Pila sobre array fijo: `Rent`/`Return` sin asignaciones mientras haya existencias.
- `Prewarm(n)` crea por adelantado (las filas visibles de la lista virtualizada se crean durante la carga).
- `IPoolable.OnRent/OnReturn` para reiniciar estado; `onDestroy` para `QueueFree()` de nodos sobrantes.
- `PooledObject<T>`: handle `using` de tipo struct.
- La versión concurrente usa `System.Threading.Lock` (.NET 9+), que no asigna al adquirirse.

### 5.3 `ValueStringBuilder`

- `ref struct` sobre un `Span<char>` del llamador (normalmente `stackalloc`); al crecer, alquila de `ArrayPool<char>.Shared` y lo devuelve en `Dispose`.
- `AppendSpanFormattable<T>(T) where T : ISpanFormattable`: formatea números, fechas y `TimeSpan` directamente al buffer con `InvariantCulture`, sin boxing.
- `AsSpan()` permite usar el resultado sin crear `string`. `ToString()` es la única operación que asigna.

### 5.4 `FixedText256` / `FixedChars256`

- Texto de hasta 256 caracteres guardado **por valor** gracias a `[InlineArray(256)]` (C# 12+). Permite que `LogEntry` sea un struct sin referencias al heap.

## 6. Logger sin asignaciones (`src/Core/Logging`)

```
Productores (cualquier hilo)                 Hilo "MonshouNoMusic.Logger"
  Logger.Log(level, cat, $"...")   ──copia──►  LogEntry[] circular  ──►  ILogSink[] (Godot, fichero)
  (sin heap, sin E/S)                          preasignada (2048)        (E/S fuera del hot-path)
```

- **Nivel deshabilitado:** `LogInterpolatedStringHandler` recibe `level` mediante `[InterpolatedStringHandlerArgument("level")]` y devuelve `shouldAppend=false`: los argumentos ni siquiera se formatean.
- **Nivel habilitado:** el handler formatea a un buffer de `ArrayPool` y `Logger` lo copia en un slot `LogEntry` preasignado. Hay sobrecargas explícitas para `int`, `long`, `uint`, `ulong`, `float`, `double` y `TimeSpan`. El resto de tipos `ISpanFormattable` usa una ruta genérica marcada con `AggressiveOptimization` para que el JIT elimine el boxing desde la primera llamada.
- **Backpressure:** con la cola llena el mensaje se descarta y se suma a `Logger.DroppedCount`. El productor nunca espera a la E/S.
- **Consumidor:** espera 100 ms o hasta una señal inmediata si llega un `Error`/`Critical`, drena la cola y hace flush.
- **Sinks:** `GodotLogSink` (`GD.Print`/`GD.PushWarning`/`GD.PushError`; en Android acaba en logcat) y `FileLogSink` (rotación por tamaño: `monshounomusic.log`, `.1.log`… en `user://logs`).
- **Categorías** como `enum` (`LogCategory.Audio`, `.Scanner`…): sin strings en el productor.

```csharp
Logger.Info(LogCategory.Audio, "Reproductor listo");
Logger.Log(LogLevel.Debug, LogCategory.Decoder, $"FLAC {sampleRate} Hz, {channels} ch, buffer {fill:F1}%");
Logger.Exception(LogCategory.Storage, ex, "Borrado de pista");   // no es hot-path
```

**Regla para el callback de audio en tiempo real:** registrar solo errores. El encolado toma un `Lock` durante unos nanosegundos y nunca espera a la E/S, pero en tiempo real se evita cualquier contención.

## 7. Eventos sin asignaciones (`src/Core/Events`)

- Los eventos son `readonly record struct` (`TrackChangedEvent`, `MediaCommandEvent`, `AudioFocusChangedEvent`…).
- `IEventListener<T>.OnEvent(in T e)` sustituye a los delegados: suscribirse y publicar no crea closures.
- `EventChannel<T>`: lista de listeners con copy-on-write. `Publish` recorre una instantánea inmutable, sin bloqueo y sin asignar.
- `DeferredEventChannel<T>`: cola circular preasignada para publicar **desde hilos de fondo** (escáner, plugin Android, decodificador). El hilo principal la drena con `Dispatch()` una vez por frame. Política configurable al saturarse (sobrescribir el más antiguo o descartar el nuevo) y protección contra reentrada.
- `AppEventHub` agrupa todos los canales; `AppBootstrap._Process` llama a `DispatchDeferred()` con `ProcessPriority = int.MinValue` (antes que cualquier otro nodo).

## 8. Modelo de dominio (`src/Core/Domain`)

| Tipo | Clase | Notas |
|---|---|---|
| `TrackId`, `PlaylistId`, `LibraryFolderId`, `ArtworkKey` | `readonly record struct` | Ids fuertes, sin confusión entre `long` |
| `Track` | `sealed record` inmutable | Compartible entre hilos; las ediciones usan `with` |
| `TrackMetadata` | `sealed record` | Título, artistas, álbum, género, año, pista/disco, compositor, letra |
| `AudioProperties` | `record struct` | Formato, duración, Hz, canales, bits, kbps y `Backend` (nativo o gestionado) |
| `ReplayGainInfo` | `record struct` | `NaN` = sin tag |
| `StorageLocation` | `record struct` | Ruta más identidad `MediaStore` (`ContentUri`, `MediaStoreId`) para Scoped Storage |
| `EqualizerGains` | `[InlineArray(10)]` | 10 bandas inline (31 Hz–16 kHz, las de `AudioEffectEQ10`) |
| `PlaybackSnapshot` | `record struct` | La UI lo lee cada frame sin eventos ni asignaciones |
| `TrackQuery` | `record struct` | Filtro y orden que la Fase 2 traduce a SQL parametrizado |

El mapeo de formato a backend queda fijado en `AudioProperties.Backend`: MP3, Ogg Vorbis y WAV usan `NativeGodotStream`; FLAC usa `ManagedStreaming`.

## 9. Resultados y errores (`src/Core/Results`)

- `Result` y `Result<T>` son `readonly struct`: devolverlos no asigna. Los flujos esperables (fichero corrupto, permiso denegado, SD extraída) **no lanzan excepciones**.
- `ErrorCode` cubre ficheros (incluido `UserConsentRequired` para `MediaStore.createDeleteRequest/createWriteRequest`), formatos, metadatos, base de datos y plataforma.
- `FileOperationRequest` / `FileOperationOutcome` modelan borrar, mover, renombrar y escribir metadatos.

## 10. Contratos (`src/Core/Contracts`)

| Área | Interfaces | Fase que las implementa |
|---|---|---|
| Audio | `IAudioEngine`, `IPlaybackQueue`, `IAudioDecoder`, `IAudioDecoderFactory`, `IEqualizer`, `ISpectrumProvider` | 2 |
| Storage | `ILibraryRepository`, `ILibraryScanner`, `IFileOperationService`, `IStorageVolumeProvider`, `ISettingsStore` | 2 |
| Metadata | `IMetadataReader`, `IMetadataWriter`, `IArtworkCache<TTexture>`, `IPlaylistRepository`, `IPlaylistInterop`, `ILyricsProvider` | 3 |
| Platform | `IPlatformServices` (ya implementada), `IMainThreadDispatcher` (ya implementada), `IMediaSessionBridge`, `IStoragePermissionService`, `IDeviceOrientationService` | 1, 2 y 4 |
| UI | `IThemeService`, `IVirtualListDataSource<TRow>`, `IVirtualRow` | 4 |

Decisiones de diseño de los contratos:

- **Paginación sin listas:** `QueryTrackIdsAsync(query, offset, Memory<TrackId> destination)` escribe en un buffer reutilizable del llamador. La lista virtualizada pide solo la ventana visible.
- **Hot-paths explícitos:** los métodos que se llaman cada frame (`IAudioEngine.Tick`, `ISpectrumProvider.ReadMagnitudes`, `IMediaSessionBridge.Poll`, `IDeviceOrientationService.Update`, `IVirtualListDataSource.Bind`) están documentados como Zero-GC obligatorio.
- **Consentimiento Android:** `IStoragePermissionService.RequestModificationConsentAsync` agrupa los elementos en un único diálogo del sistema.
- **Plugin Android:** `AndroidPluginContract` fija el nombre del singleton (`MonshouNoMusicAndroid`) y los nombres de métodos y señales que implementará el plugin Kotlin v2 de la Fase 2.

## 11. Utilidades (`src/Utils`)

| Utilidad | Qué resuelve |
|---|---|
| `PathSanitizer` | Nombres válidos en NTFS, ext4, APFS y FAT32/exFAT (SD): caracteres prohibidos, nombres reservados de Windows (`CON`, `COM1`…), puntos y espacios finales, longitud y pares sustitutos. Opera sobre `Span`. |
| `AtomicFile` | Escritura atómica: temporal en el mismo directorio, `Flush(true)` y `File.Replace`, con fallback a `File.Move(overwrite)` si el sistema de ficheros no soporta `Replace` (restaurando la copia de seguridad si hace falta). Limpieza de temporales huérfanos al arrancar. Traduce excepciones a `ErrorCode` (disco lleno, fichero en uso, acceso denegado…). |
| `AudioFormatSniffer` | Detecta el formato **por contenido**: `fLaC`, `OggS` + paquete `vorbis`, `RIFF/WAVE`, trama MPEG Layer III, y ID3v2 antepuesto (tamaño synchsafe y footer v2.4). Rechaza Ogg-FLAC y Opus, que el pipeline no soporta. |
| `SafeFileProbe` | Existencia, tamaño mínimo, lectura aleatoria y prueba de escritura sin excepciones. |
| `PathUtils` | `IsUnderRoot` sensible al SO, rutas relativas para `.m3u8` y nombre libre con sufijo " (n)". |
| `TimeFormatter` | `m:ss` / `h:mm:ss` en `Span<char>`. |
| `DurationLabelCache` | Godot exige `string` en `Label.Text`. Cada etiqueta de segundo se crea una sola vez y se reutiliza, así que la barra de progreso no genera basura. |
| `SearchNormalizer` | Minúsculas, sin diacríticos (é→e, ñ→n, ß→ss…), sin puntuación. Se usa igual al indexar y al buscar. |
| `AudioMath` | dB↔lineal, crossfade de igual potencia, ReplayGain con preamp y anti-clipping, suavizado independiente del framerate, ganancia, mezcla y pico con SIMD (`Vector<float>`). |
| `PooledBuffer<T>` | Alquiler de `ArrayPool` con longitud exacta y `using`. |
| `Fnv1a64` | Hash estable entre ejecuciones (claves de carátula y de ruta, insensible a mayúsculas). |
| `MonotonicClock`, `RateLimiter` | Tiempo de alta resolución y limitador de frecuencia (visualizador a 60/120 FPS, refresco de la notificación a 1 Hz). |
| `AllocationProbe` | Mide bytes asignados en un bloque. Base de los tests de 0 GC de la Fase 5. |
| `ThrowHelper` | Lanzadores no inlineables para mantener pequeños los métodos calientes. |

## 12. Arranque (`src/App/AppBootstrap.cs`)

1. `_EnterTree`: crea `GodotPlatformServices` (rutas `user://`, caché, logs, escala de pantalla y API de Android vía plugin si existe).
2. Arranca `Logger` con `GodotLogSink` + `FileLogSink` (si el disco falla, sigue solo con Godot).
3. Engancha `AppDomain.UnhandledException` y `TaskScheduler.UnobservedTaskException` al logger.
4. Registra `IPlatformServices`, `IMainThreadDispatcher` y `AppEventHub` en el `ServiceRegistry`.
5. Limpia temporales huérfanos de escrituras atómicas interrumpidas.
6. `_Process`: drena el dispatcher (máx. 256 elementos por frame) y los canales diferidos.
7. `_Notification`: segundo plano → flush del log; aviso de memoria baja; cierre → apagado ordenado (servicios en orden inverso y flush final del logger).

`BootDiagnosticsView` (escena principal provisional) muestra plataforma, renderer, rutas y contadores de GC. Solo reconstruye su texto si cambian los contadores; en reposo no asigna nada.

## 13. Garantías y límites conocidos

- **Zero-GC verificado** (0 bytes en 1.000 iteraciones tras el calentamiento) en: `RingBuffer.Write/Read`, `ValueStringBuilder` (incluido el crecimiento vía pool), `ObjectPool.Rent/Return`, `Logger.Log` (nivel habilitado y deshabilitado), `EventChannel.Publish`, `DeferredEventChannel.Enqueue/Dispatch`, `DurationLabelCache.Get` y `AudioMath`. Probado en Release y en Debug sin optimizar.
- Para tipos struct no primitivos en el logger (p. ej. enums propios), el Zero-GC está garantizado en builds optimizadas (las exportaciones). En Debug sin optimizar puede aparecer boxing.
- Los mensajes de log se truncan a 256 caracteres (se marca con `…`).
- `RingBuffer.Clear()` exige que productor y consumidor estén detenidos (seek con el decodificador pausado).
- `ServiceRegistry.Get<T>()` no es hot-path: hay que resolver una vez y guardar en un campo.

## 14. Cómo compilar y probar

```bash
cd MonshouNoMusic
dotnet build -c Debug           # o abrir project.godot en Godot 4.8 .NET y pulsar Play
godot --headless --path . --quit-after 120   # humo: debe imprimir "Arranque" y "Apagado ordenado"
```

Logs en `user://logs/monshounomusic.log`. En Linux es `~/.local/share/godot/app_userdata/Monshou No Music/logs/`; en Windows, `%APPDATA%\Godot\app_userdata\Monshou No Music\logs\`.

## 15. Siguiente fase

**Fase 2 — `Fase2_Audio_Storage_Background.zip`:** motor de audio (gapless con doble reproductor, crossfade, EQ10, espectro Zero-GC, decodificador FLAC streaming), SQLite WAL + escáner multi-ruta + operaciones de fichero seguras, y el plugin Android v2 (Kotlin + Gradle) con `ForegroundService` + `MediaSessionCompat`, todo contra los contratos definidos aquí.
