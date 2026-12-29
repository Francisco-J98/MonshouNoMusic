# Monshou No Music — Manual técnico

**Versión 1.1.5** · Godot 4.8 .NET · C# 14 / .NET 10 LTS · renderer Compatibility (`gl_compatibility`)
· Windows, Linux, macOS y Android 7+ (API 24–36)

Este manual es la referencia única para compilar, probar, exportar, mantener y ampliar el
reproductor. El detalle de diseño de cada subsistema está en los documentos de fase, que se
enlazan en cada sección:
[F1](FASE_1_ARQUITECTURA.md) · [F2](FASE_2_AUDIO_Y_PLATFORM.md) · [F3](FASE_3_METADATOS_Y_PLAYLISTS.md) ·
[F4](FASE_4_UI_UX.md) · [F5](FASE_5_PRODUCCION.md).

Para usar la app, el [manual de usuario](MANUAL_USUARIO.md). Para ver qué cambió en cada versión, el
[historial](../CHANGELOG.md). Revisado el 28 de diciembre de 2026 contra el código de la 1.1.5.

---

## 1. Visión general

Reproductor de música **100 % offline**:

- biblioteca SQLite con más de 50 000 pistas, búsqueda FTS5 instantánea y varias carpetas (memoria interna, SD, USB, rutas propias);
- reproducción gapless y crossfade, EQ de 10 bandas, ReplayGain y espectro FFT;
- MP3, Ogg y WAV con los decodificadores nativos de Godot; FLAC con un decodificador propio en C#;
- edición atómica de tags y carátulas, letras `.lrc`;
- playlists manuales, inteligentes y `.m3u8`;
- temporizador de apagado, velocidad de 0,5× a 2×, navegación por carpetas y estadísticas de escucha (1.1.0);
- renombrar, mover y borrar ficheros con permisos reales, incluido Scoped Storage en Android 11+;
- segundo plano y pantalla de bloqueo en Android (servicio en primer plano + MediaSession) y teclas multimedia y bandeja en escritorio; catálogo para Android Auto (1.1.0, sin probar en un coche);
- UI adaptativa (vertical, apaisada, coche, multipanel) con temas dinámicos y rotación por sensores.

| Capa | Ficheros C# | Líneas | Responsabilidad |
|---|---:|---:|---|
| `Core/` | 59 | 4 045 | Dominio, contratos, primitivas Zero-GC, eventos, logger, `Result` |
| `Utils/` | 17 | 1 712 | Texto, rutas, IO atómica, hashing, numérica SIMD |
| `Audio/` | 20 | 5 202 | Motor (voces, bombeo, transiciones), decodificación, DSP |
| `Storage/` | 9 | 3 666 | SQLite, escáner, ficheros, playlists, ajustes |
| `Metadata/` | 26 | 4 960 | Lectura y escritura de tags, letras |
| `Platform/` | 23 | 4 429 | Android (puente al plugin Kotlin), escritorio, servicios de Godot, carátulas con `Image` |
| `UI/` | 70 | 15 599 | Shell, vistas, lista virtualizada, temas, gestos, layouts, diagnóstico |
| `App/` | 2 | 540 | Composition root (`AppBootstrap`, autoload) |
| Plugin Android (Kotlin) | — | 1 481 | Servicio, MediaSession, Android Auto, AudioFocus, MediaStore |
| Pruebas y benchmarks | — | 5 208 | §7 |

---

## 2. Arquitectura

### 2.1 Reglas de dependencia

```
App ──► UI, Audio, Platform (proyecto Godot) ──► Storage, Metadata ──► Utils ──► Core
```

- `Core`, `Utils`, `Storage` y `Metadata` son **proyectos de C# propios sin Godot** (1.1.4): usar el motor en ellos
  no compila. La decodificación, la cola y el controlador tampoco lo usan.
- La UI solo conoce contratos de `Core`. Lo comprueba `LayerTests`.
- Reglas completas, garantías y dónde poner lo nuevo: [Arquitectura por capas](ARQUITECTURA_CAPAS.md).
- Los contratos viven en `Core/Contracts`. Las implementaciones se registran en
  `ServiceRegistry` desde `App/AppBootstrap.cs`, el único sitio que conoce todas las capas.
- Comunicación entre capas: `AppEventHub`. Usa canales `EventChannel<T>` con eventos `struct` y
  oyentes `IEventListener<T>` (sin delegados ni boxing). La versión `DeferredEventChannel<T>` lleva
  los eventos de otros hilos al hilo principal en `_Process`.

### 2.2 Hilos

| Hilo | Propietario | Trabajo |
|---|---|---|
| Principal de Godot | Motor | UI, `_Process`, despacho de eventos diferidos, `Tick` del motor |
| `MonshouNoMusic.AudioPump` | `AudioEngine` | Cola de comandos, voces, fundidos, gapless y crossfade. **Sigue vivo con la app en segundo plano** |
| `DecodeWorker` | Audio | Decodificación FLAC (unos 2 s por fuente en `RingBuffer<float>`) y remuestreo |
| `MonshouNoMusic.Logger` | Logger | Formatea y escribe logs (productores sin asignaciones) |
| `AndroidJniThread` | `AndroidPluginBridge` | Llamadas al plugin que no salen del hilo principal (1.0.7) |
| Temporizador de .NET | `PlaybackController` | Temporizador de apagado. No usa `_Process`, que Android detiene en segundo plano (1.1.0) |
| Pool de .NET | Storage y Metadata | Escaneo (`Channel<T>`), SQLite, escritura de tags, carátulas |

### 2.3 Flujo de reproducción

```
PlaybackController ──Play/PrepareNext──► AudioEngine (cola de comandos)
        ▲                                   │ hilo de bombeo
        │ OnTrackStarted / OnNextTrackRequested / OnTrackFailed
        │                                   ▼
        │        MP3/Ogg/WAV → AudioStreamPolyphonic (voces nativas)
        │        FLAC → DecodeWorker → RingBuffer → AudioStreamGenerator
        │                                   ▼
        └── IMediaSessionBridge     Bus "Music": Amplify → EQ10 → Limiter → Spectrum
                                                    → PitchShift (solo con velocidad ≠ 1×) → Master
```

- La pista siguiente se pide 30 s antes del final.
- Si las dos pistas son FLAC de igual frecuencia, el gapless es exacto a la muestra (medido desde la 1.1.5; antes
  un fallo dejaba unos 75 ms de silencio); en el resto
  de casos tiene la precisión de un bloque de mezcla.
- La posición sale de un reloj de audio que se detiene si el driver no mezcla (1.0.7).
- La velocidad se aplica con `PitchScale` en los reproductores; «Mantener el tono» la compensa con
  `AudioEffectPitchShift` (1.1.0).
- Si la cola cambia después de enlazar la pista siguiente, se vuelve a preparar (1.0.8).
- En pausa o parado, los hilos de audio duermen y cualquier orden los despierta (1.0.8).
- Un fallo salta a la siguiente pista. Con 10 fallos seguidos, la reproducción se detiene.
- AudioFocus:
  - «puede atenuar»: volumen al 20 %;
  - pérdida transitoria: pausa y reanuda al recuperar el foco;
  - auriculares desconectados: pausa sin reanudar.

Detalle en [F2 §3](FASE_2_AUDIO_Y_PLATFORM.md).

### 2.4 Biblioteca

1. **Escáner.** Un hilo enumera las carpetas y respeta `.nomedia`, sin seguir enlaces simbólicos.
   N workers leen metadatos y los persisten en lotes de 256. El escaneo incremental compara
   tamaño y fecha (`GetFileSignaturesAsync`). Una raíz inaccesible no poda la biblioteca.
2. **SQLite** en modo WAL. Tiene índices por columna de orden y una tabla virtual FTS5 con
   búsqueda por prefijo y entrada neutralizada. Las vistas paginan por ids (`QueryTrackIdsAsync`)
   y cargan las filas visibles en lotes.
3. **Operaciones de fichero.** `FileOperationService` valida, serializa con un semáforo, delega en
   `IPlatformFileGateway` (escritorio: `File.Move` y la papelera; Android: MediaStore con
   consentimiento), reubica el `.lrc` hermano y actualiza la BD.

### 2.5 Metadatos

`TagFileRewriter`:

1. lee el original;
2. genera el fichero nuevo en un temporal (FLAC, Vorbis, ID3v2.4 o RIFF INFO+ID3);
3. lo **verifica releyéndolo**;
4. confirma el cambio:
   - en escritorio y almacenamiento propio, con `File.Replace` atómico;
   - en Scoped Storage, sobrescribiendo con diario y copia de seguridad (`OverwriteJournal`). Al
     arrancar, `RecoverInterruptedAsync` completa cualquier restauración pendiente.

Detalle en [F3](FASE_3_METADATOS_Y_PLAYLISTS.md).

### 2.6 UI

- `MainShell` resuelve el layout (`LayoutResolver`: vertical, apaisado, coche o multipanel) y
  reconstruye la navegación.
- `ThemeService` aplica los temas AMOLED `#000000`, Pizarra `#121212`, Claro `#FAFAFA` y Estelar
  `#05070F`, con acento manual o tomado de la carátula (desactivado por defecto desde la 1.0.6) (`DominantColorExtractor`, Zero-GC).
- `VirtualList` recicla unas 15 filas para cualquier tamaño de lista.
- `OrientationDecider` usa `Input.GetGravity()` como señal principal, con histéresis.
  `DisplayServer.OrientationChanged` solo se usa si no hay gravedad (1.0.2).

Detalle en [F4](FASE_4_UI_UX.md).

---

## 3. Datos en disco

Todo vive en `OS.GetUserDataDir()`:

| SO | Ruta |
|---|---|
| Linux | `~/.local/share/godot/app_userdata/Monshou No Music/` |
| Windows | `%APPDATA%\Godot\app_userdata\Monshou No Music\` |
| macOS | `~/Library/Application Support/Godot/app_userdata/Monshou No Music/` |
| Android | almacenamiento interno de la app |

| Fichero | Contenido | Robustez |
|---|---|---|
| `library.db` (+ `-wal`, `-shm`) | Biblioteca, carpetas, playlists, estadísticas, historial de reproducciones y posición de pistas largas (esquema v2, 1.1.0) | WAL, transacciones por lote, migraciones versionadas. Una base de la 1.0.x se actualiza sola al abrirla; una versión anterior de la app no abre una base v2 |
| `settings.json` | Ajustes | Escritura atómica; si está corrupto (también con UTF-8 inválido) se aparta a `.corrupt` y se usan valores por defecto; valores acotados; máximo 1 MB |
| `session.bin` | Cola, índice, posición, repetición y aleatorio | Binario con versión; si está truncado o es de otra versión se ignora |
| `logs/` | Logs rotados | Tamaño máximo por fichero y número de ficheros acotados |
| `lyrics/` | Letras privadas (cuando la carpeta de la pista no es escribible) | Escritura atómica |
| `cache/artwork/`, `cache/tagwrite/` | Miniaturas de carátulas; temporales, diarios y copias de escritura de tags | Recuperación al arrancar; huérfanos eliminados |

Si se borra la carpeta completa, la app vuelve al estado inicial: vuelve a escanear y no toca
ninguna pista del usuario.

---

## 4. Entorno de desarrollo

| Herramienta | Versión |
|---|---|
| Godot | **4.8 .NET** (`Godot_v4.8-stable_mono_*`) y plantillas `4.8.stable.mono` |
| .NET SDK | 10.0.1xx o posterior de .NET 10. El repositorio usa identificadores SHA-256, que los 10.0.1xx no leen: por eso `Directory.Build.props` desactiva las consultas a Git |
| NuGet | `Microsoft.Data.Sqlite` 10.0.16 (incluye `e_sqlite3` nativo para win/linux/osx/android), `Tmds.DBus.Protocol` 0.95.2 (MPRIS) |
| Android (opcional) | SDK plataforma 36 + build-tools, JDK 17–21. Recompilar el plugin: AGP 8.13, compileSdk 36, minSdk 24 |

```bash
dotnet build                  # o abrir project.godot en el editor
godot --path .                # ejecutar
```

Configuraciones del csproj:

- `Debug` y `ExportDebug`;
- `ExportRelease`: optimizado, sin PDB, define `MP_RELEASE`.

`<WarningsAsErrors>nullable</WarningsAsErrors>` y `AnalysisLevel=latest-recommended`. El proyecto
compila con **0 avisos**; mantenlo así, porque CI usa `-warnaserror`.

---

## 5. Reglas de código (obligatorias)

1. **Zero-GC en hot-paths.** Afecta al bombeo de audio, `_Process`, espectro, progreso, scroll,
   gestos y sensores. Prohibido:
   - `new` de clases;
   - LINQ;
   - lambdas que capturan variables;
   - boxing de `Variant`;
   - concatenación o interpolación a `string`.

   Usa en su lugar:
   - `Span<T>`, `stackalloc` y `ArrayPool<T>`;
   - `StringName` cacheados;
   - `ValueStringBuilder` y `DurationLabelCache`;
   - para logs, `Logger.Log(level, cat, $"...")`: el handler interpolado no asigna y no evalúa los argumentos si el nivel está filtrado.

   Cualquier código nuevo en un hot-path debe tener su entrada en `tests/MonshouNoMusic.Benchmarks`.
2. **APIs reales.** Verifica cada API de Godot contra `GodotSharp.dll` 4.8. Por ejemplo, dentro de
   un `Control`, `LayoutMode` es la propiedad `int`; para el enum del dominio usa el alias
   `AppLayout`.
3. **Errores como valores.** Las operaciones de IO devuelven `Result`/`Result<T>` con `ErrorCode`.
   Las excepciones de IO se capturan con `AtomicFile.IsIoException` y se traducen con `MapException`.
4. **Escrituras atómicas** (`AtomicFile`) en cualquier fichero del usuario o de la app.
5. **Entrada externa = no confiable.** Toda entrada externa (tags, `.lrc`, `.m3u8`, JSON, rutas) tiene
   límite de tamaño, se sanea (`TextSanitizer`, `PathSanitizer`) y debe tener su prueba de fuzzing
   en `tests/MonshouNoMusic.Tests/Security`.
6. **Capas.** Nada de `using Godot` en `Core`, `Utils`, `Storage` ni en la lectura y escritura de
   `Metadata`. Si un tipo nuevo necesita Godot, va en `Platform`, `UI` o en una implementación
   concreta, y se excluye en `tests/SharedSources.props`.

---

## 6. Plataformas

### 6.1 Android

- **Plugin v2** en Kotlin:
  - fuente en `android-plugin/`;
  - AAR precompilados en `addons/MonshouNoMusicAndroid/bin/{debug,release}`;
  - registro en el editor con `export_plugin.gd`, que también declara las dependencias Maven `androidx.media:media:1.7.0` y `androidx.core:core:1.17.0`.
- Recompilar el plugin: `cd android-plugin && ./gradlew :plugin:assembleRelease :plugin:assembleDebug`.
  Después copia los AAR a `addons/MonshouNoMusicAndroid/bin/`. Desde la 1.1.2 hace falta el NDK 29.0.14206865 y CMake 3.22.1.
- **Salida de audio (1.1.2):** el AAR trae una `libOpenSLES.so` propia que sustituye a la del sistema solo dentro de la app
  (§13). `AudioOutputLoader`, un `ContentProvider`, la carga antes que Godot. Si Godot cambia de driver de audio, hay que
  revisarla: en el registro debe aparecer `MonshouNoMusicAudio: salida abierta`.
- **Segundo plano:** `PlaybackService` en primer plano (`mediaPlayback`) con wake lock parcial y
  `MediaSessionCompat`. El hilo de bombeo C# sigue funcionando cuando Godot pausa su bucle.
  Funcionamiento detallado en [F2 §6.1](FASE_2_AUDIO_Y_PLATFORM.md).
- **Permisos:** `READ_MEDIA_AUDIO` (13+), `READ_EXTERNAL_STORAGE` (≤ 12), `POST_NOTIFICATIONS`,
  `FOREGROUND_SERVICE(_MEDIA_PLAYBACK)` y `WAKE_LOCK`. Renombrar, mover y borrar en Android 11+
  usa `MediaStore.createWriteRequest/createDeleteRequest`, con el consentimiento del sistema.
- **Exportación:** Gradle obligatorio. ABIs arm64-v8a y x86_64; el runtime .NET de Android no
  tiene 32 bits.
- **Android Auto (1.1.0):** `PlaybackService` es además un `MediaBrowserServiceCompat` exportado. El
  catálogo (cola, playlists, álbumes, artistas, favoritas, recientes, «todo en aleatorio») lo sirve
  `MediaBrowseCatalog` (C#, sin dependencias de Android) a través de `AndroidAutoBridge`: el plugin emite
  `browse_request` / `play_request` y la app responde con `provideChildren`.
  - Solo se aceptan como navegadores la propia app, el sistema, las apps preinstaladas y una lista corta
    (Android Auto, asistente de Google, Wear OS) si vienen de Google Play (1.1.3): `PlaybackService.isTrustedBrowser`.
  - El audio lo produce Godot, así que **la app tiene que estar abierta en el teléfono** (puede estar en
    segundo plano). Si Android Auto se conecta con la app cerrada, muestra «Abre Monshou No Music en el
    teléfono para empezar».
  - Un APK instalado a mano no aparece en Android Auto hasta activar *Ajustes de Android Auto → versión
    (pulsar 10 veces) → Ajustes de desarrollador → Fuentes desconocidas*. Publicada en Google Play no hace
    falta, pero Google revisa las apps de coche antes de aprobarlas.

### 6.2 Escritorio

- Windows: teclas multimedia globales (`RegisterHotKey`) y bandeja (`StatusIndicator`).
- Linux: MPRIS por D-Bus. Sin bus de sesión, recurre a las teclas con la ventana enfocada.
- macOS: teclas multimedia con la ventana enfocada.
- Arrastrar carpetas a la ventana las añade a la biblioteca.
- Borrar envía a la papelera del sistema.

---

## 7. Calidad

| Comando | Qué valida |
|---|---|
| `dotnet test tests/MonshouNoMusic.Tests -c Release` | 712 pruebas: unitarias, de arquitectura, integración, fuzzing y seguridad ([F5 §3–6](FASE_5_PRODUCCION.md)) |
| `dotnet run -c Release --project tests/MonshouNoMusic.Benchmarks` | 23 hot-paths a 0 B/op. Código de salida 1 si alguno asigna |
| `godot --headless --path . res://scenes/Diagnostics/AudioSmokeTest.tscn` | Motor de audio real con la biblioteca del usuario |
| `godot --headless --path . res://scenes/Diagnostics/MetadataSmokeTest.tscn` | Carátulas, caché LRU y tags reales, solo sobre copias |
| `godot --path . res://scenes/Diagnostics/UiSmokeTest.tscn` | 33 comprobaciones: layouts, secciones, temas, 200 000 filas a 0 B, entrada táctil sintética |
| `godot --path . res://scenes/Diagnostics/UiClickTest.tscn` | 123 comprobaciones (incluye arrastre y toques táctiles, riel en apaisado, ancho y alto de páginas a 360 dp, abrir álbumes, modo coche en móviles y playlist inteligente) con clics reales sobre la app arrancada como en producción: servicios conectados, biblioteca, reproducir, temas, acento, modo coche, añadir carpeta, ecualizador, playlists, temporizador, velocidad y estadísticas |
| `bash android-plugin/tests-native/run.sh` | La salida de audio de Android (`audio_output.c`) contra un AAudio simulado: cambio de salida, aperturas fallidas, dispositivo congelado, pausas y muestras sin perder. `SANITIZE=thread` o `SANITIZE=address,undefined` para los sanitizadores |
| `python3 tests/Differential/playback.py /ruta/a/godot` | Graba lo que suena en la app y lo compara con el original: FLAC bit a bit, uniones y fundidos |
| `python3 tests/Differential/differential.py decode` (o `read`, `write`) | La app contra libFLAC, FFmpeg y Mutagen. Junto con fuzzing, sanitizadores y mutación: [pruebas avanzadas](PRUEBAS_AVANZADAS.md) |
| `bash tests/Fixtures/generate_fixtures.sh` | Regenera las muestras (requiere `ffmpeg` y `flac`) |

Las escenas de diagnóstico salen con código 0 si todo pasa y 1 si algo falla. Se excluyen de las
exportaciones.

Última ejecución: 28 de diciembre de 2026 sobre la 1.1.5 en Linux, todo correcto. `UiClickTest` necesita una
ruta de usuario corta: con una carpeta personal más larga falló 1 de 115 (en la 1.1.0) («importar .m3u8 cabe», 352 dp de 344), porque
el ancho del selector de archivos depende de la longitud de la ruta. Con una ruta corta pasan todas.

---

## 8. Exportación y publicación

Presets en `export_presets.cfg`:

- Windows Desktop;
- Linux;
- macOS (universal);
- Android APK;
- Android AAB.

Comandos, firma y verificación en [F5 §8](FASE_5_PRODUCCION.md). En resumen:

1. Sube la versión en `project.godot` (`config/version`) y en `MonshouNoMusic.csproj`
   (`<Version>`). En Android, incrementa también `version/code` en los presets.
2. `dotnet build -c ExportRelease` y luego `godot --headless --path . --import`.
3. `godot --headless --path . --export-release "<preset>" <salida>`.
4. Para que un APK de prueba se instale encima del anterior, fírmalo siempre con el mismo keystore. Los APK de la
   1.0.7 a la 1.1.5 usan `build-keys/debug.keystore`, que se guarda aparte del código. Desde la 1.1.3 se exportan con
   `--export-release` y esa misma clave en las variables de abajo: así no son depurables (§14).
   Android release: keystore propio. Pasa las credenciales por el diálogo o con las variables
   `GODOT_ANDROID_KEYSTORE_RELEASE_PATH`, `GODOT_ANDROID_KEYSTORE_RELEASE_USER` y
   `GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD`. **Nunca las guardes en el preset ni en el repositorio.**
5. CI: crea una etiqueta `vX.Y.Z` y el job `export` publica los cinco artefactos (ver los secretos
   necesarios en F5 §9).

---

## 9. Resolución de problemas

| Síntoma | Causa | Solución |
|---|---|---|
| `Failed to create an autoload, script 'res://src/App/AppBootstrap.cs' is not compiling` al abrir o exportar | El ensamblado no está compilado o está desactualizado | `dotnet build` antes de abrir o exportar en modo headless |
| Exportación Android: «Gradle build required» o falta `android/build` | Plantilla de compilación no instalada | Editor → Proyecto → Instalar plantilla de compilación Android, o `--install-android-build-template` |
| Exportación Android: SDK o JDK no encontrados | Ajustes del editor | Editor → Ajustes → Exportar → Android: `android_sdk_path` (con plataforma 36 y build-tools) y `java_sdk_path` (JDK 17–21) |
| `ERROR: EditorSettings not instantiated yet … shutdown_adb_on_exit` al terminar una exportación headless | Aviso del editor durante el apagado | Ninguna: la exportación es correcta (código 0) |
| La app no arranca y el log indica ajustes corruptos | `settings.json` dañado | Se aparta solo a `settings.json.corrupt`. Si persiste, bórralo |
| Biblioteca vacía tras extraer la tarjeta SD | La carpeta es inaccesible, no se ha borrado | Las pistas se conservan. Al volver a montarla, el siguiente escaneo las reactiva |
| Linux sin controles en el panel del sistema | No hay bus D-Bus de sesión | El log lo indica (`MPRIS disabled`). Las teclas siguen funcionando con la ventana enfocada |
| macOS: «no se puede abrir porque no se puede verificar el desarrollador» | Build sin notarizar | Clic derecho → Abrir, o firmar y notarizar (F5 §8.2) |
| La app dice que no puede abrir la biblioteca tras instalar una versión anterior | La 1.1.0 la actualizó al esquema 2 | Vuelve a la 1.1.0 o borra los datos de la app |
| Android Auto no muestra la app | APK instalado a mano | Activa «Fuentes desconocidas» en los ajustes de desarrollador de Android Auto (§6.1) |
| Android: la música se para al cambiar de altavoz o auriculares | §13 | Desde la 1.1.2 se reconecta sola. Mira «Salida de audio» en «Copiar diagnóstico», o `adb logcat -s MonshouNoMusicAudio` |
| Android: la música se corta al apagar la pantalla | Optimización de batería del fabricante | Ajustes → Batería → sin restricciones para Monshou No Music |

Logs: `user://logs/`. En Android también por `adb logcat -s godot`. El nivel se ajusta en
`AppBootstrap`; en release el mínimo es `Info`.

---

## 10. Cómo ampliar

| Quiero… | Dónde |
|---|---|
| Un formato de audio nuevo | Decodificador en `Audio/Decoding` (`IAudioDecoder`) + registro en `AudioDecoderFactory` + lector en `Metadata/Reading` + escritor en `Metadata/Writing` + extensión en `AudioFormatSniffer.FromExtension` + muestras en `generate_fixtures.sh` + pruebas bit a bit y de fuzzing |
| Una regla de lista inteligente | `SmartPlaylistQuery` (SQL **parametrizado**) + validación de operadores + prueba de inyección |
| Una vista | `UI/Views`, solo con contratos de `Core` tomados de `UiContext` ([capas §6](ARQUITECTURA_CAPAS.md#6-dónde-va-lo-nuevo)) + escena `.tscn` + sección en `Navigation`. Usa `VirtualList` para listas y `NodeLifetime.FreeDetached` en `Predelete` |
| Un ajuste | `AppSettings` (Core) + lectura **acotada** en `JsonSettingsStore.TryParse` + escritura + prueba de ida y vuelta y de valores fuera de rango |
| Un comando de la plataforma | `MediaCommand` + `PlaybackController.OnEvent` + puente Android y escritorio |

---

## 11. Checklist de publicación (QA manual en dispositivos)

Lo automatizado está en §7. Antes de publicar, en dispositivos reales:

- [ ] Android gama baja (2–3 GB RAM) y tablet: abrir una biblioteca de 10 000+ pistas, hacer scroll rápido, buscar y rotar en modo automático y coche.
- [ ] Android 11, 13 y 15: conceder y denegar permisos; renombrar, mover y borrar con el diálogo de consentimiento; editar tags de una pista de otra app.
- [ ] Segundo plano 30 min con la pantalla apagada: controles en la notificación, pantalla de bloqueo, auriculares con cable y Bluetooth (AVRCP), llamada entrante (foco) y desconexión de auriculares.
- [ ] Salida externa (1.1.2), en un S25 Ultra: 30 min con auriculares o altavoz Bluetooth; cambiar entre Bluetooth, USB y altavoz del móvil mientras suena; apagar y encender el altavoz; pausar 5 min con la pantalla apagada y reanudar desde el propio dispositivo.
- [ ] Extraer la SD durante la reproducción y volver a insertarla.
- [ ] Windows 10/11: teclas multimedia globales, bandeja, borrar a la papelera, arrastrar carpetas.
- [ ] macOS (Apple Silicon e Intel): primera apertura, teclas con la ventana enfocada.
- [ ] Linux (GNOME/KDE): MPRIS en el panel del sistema.
- [ ] Gapless (álbum en directo FLAC) y crossfade de 6 s entre MP3 y FLAC.
- [ ] Batería: 1 h de reproducción con la pantalla apagada. Comparar con el reproductor del sistema.
- [ ] Temporizador de apagado (1.1.0) de 5 min con la pantalla apagada: baja el volumen y pausa. «Al terminar esta canción» no empieza la siguiente.
- [ ] Velocidad 0,5× / 1,5× / 2× con MP3 y FLAC, con y sin «Mantener el tono»: sin cortes, y la barra de la notificación avanza al mismo ritmo que la de la app.
- [ ] Android Auto (coche real o Desktop Head Unit), con «Fuentes desconocidas» activado y la app abierta en el teléfono: aparecen las secciones, se puede reproducir un álbum y una playlist, los botones del volante funcionan y «reproduce … en Monshou No Music» por voz encuentra la canción.

> **Regla de arranque (1.0.1).** Ningún nodo de la escena principal debe resolver servicios del
> `ServiceRegistry` en `_EnterTree`: el autoload `AppBootstrap` los registra en su `_Ready`, que se
> ejecuta después de todos los `_EnterTree`. Hay que resolverlos en `_Ready` o más tarde.
> `UiClickTest` falla si se incumple.

> **Reglas táctiles (1.0.2).**
> - Todo contenedor desplazable de la UI debe ser `TouchScrollContainer`, no `ScrollContainer`. Si no,
>   en Android no se puede arrastrar empezando sobre un botón.
> - Los sensores que use la app deben activarse en `project.godot` (`input_devices/sensors/*`): Godot 4.8
>   los trae apagados.
> - Para revisar layouts de móvil en escritorio: `godot --path . -- --mobile-preview=2.75`.

> **Reglas de Android y vertical (1.0.4).**
> - Ninguna biblioteca nativa de NuGet para `linux-*` debe acabar en el APK. El RID `android-*` cae a
>   `linux-*` cuando el paquete no trae binario Android; `MonshouNoMusic.csproj` retira
>   `libe_sqlite3.so` para que quede la del AAR. Tras exportar:
>   `unzip -p app.apk lib/arm64-v8a/libe_sqlite3.so > s.so && readelf -d s.so` no debe mostrar `libc.so.6`.
> - Anclar a pantalla completa siempre con `SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect)`, nunca con
>   `SetAnchorsPreset`, que conserva márgenes calculados antes de tener tamaño y puede dejar el control
>   con altura 0 (1.0.6). Para centrar algo (avisos de lista vacía), tampoco `SetAnchorsPreset(Center)`:
>   el control crece solo hacia la derecha. Se usa un contenedor `FullRect` con alineación centrada (1.0.7).
> - Ninguna llamada al plugin Android desde hilos del pool: `AndroidPluginBridge` las pasa al hilo JNI
>   dedicado. La sesión multimedia se actualiza solo a través de `AndroidMediaSessionBridge` (1.0.7).
> - Un `Label` con texto variable (estados, errores, rutas) debe ajustar (`AutowrapMode`) o recortar
>   (`TextOverrunBehavior` + `ClipText`). Si no, su ancho mínimo ensancha la página por encima de la
>   pantalla. `UiClickTest` lo comprueba a 360 dp.

---

## 12. Fallos de la 1.1.0 corregidos en la 1.1.1

Encontrados el 23 de diciembre de 2026 al hacer las capturas de la 1.1.0 y corregidos el mismo día. No queda ninguno
abierto. Comprobado en Linux con las pruebas de la tabla y con capturas; no en un teléfono.

| # | Fallo en la 1.1.0 | Causa | Arreglo | Prueba |
|---|---|---|---|---|
| 1 | **La letra salía con una letra por línea**, en móvil y en escritorio | El margen que envuelve las líneas dentro del desplazable medía su mínimo | `LyricsView`: el margen lleva `SizeFlagsHorizontal = ExpandFill` | `UiClickTest`: «letra: el texto ocupa el ancho de la página» |
| 2 | El modo coche se cortaba por la derecha en vertical | Los cinco botones a tamaño completo piden 544 dp y un teléfono tiene de 360 a 430 | `CarModeView`: en vertical el tamaño de los botones depende también del ancho; por debajo de 400 dp se estrechan huecos y márgenes | `UiClickTest`: «modo coche … cabe a lo ancho» a 411×891 y 360×780 (necesita 396 y 348) |
| 3 | El panel derecho de escritorio se cortaba | La fila de transporte pedía 368 dp con los márgenes y el panel tiene 344 | `NowPlayingView`: separación de 4 dp en esa fila | `UiClickTest`: «escritorio: el panel derecho cabe a lo ancho» (necesita 344 de 344) |
| 4 | No se mostraban las carátulas `cover.jpg`, `folder.jpg` o `front.jpg` de la carpeta | El escáner solo daba clave de carátula a las pistas con imagen incrustada | `LibraryScanner` consulta `FolderArtwork.ExistsIn` (nuevo, en `Utils/IO`), una vez por carpeta. El lector usa la misma lista de nombres | xUnit `Scanner_FolderCoverGivesArtworkToTracksWithoutEmbeddedPicture` |
| 5 | «Acento desde la carátula» no se notaba hasta la siguiente canción | Activar la opción no volvía a extraer el color | `ThemeService` recuerda la carátula de la pista actual y la usa al activar la opción | Captura `movil_reproductor_acento_caratula.png`; sin prueba automática |

Límites del arreglo 4: las pistas que ya estaban en la biblioteca no se vuelven a leer en un escaneo normal, así que hace
falta un «Reescaneo completo». Lo mismo si se añade o se cambia la imagen de la carpeta más tarde.

---

## 13. Paradas con salida de audio externa (1.1.2)

**Síntoma.** En un Galaxy S25 Ultra la música fallaba o se paraba con reproductores externos.

**Causas.** Salen de leer el código de Android y de Godot. No se han reproducido: en el emulador, la salida antigua también se
recuperó al reiniciar el servidor de audio.

| # | Causa probable | Arreglo |
|---|---|---|
| 1 | Al cambiar de salida, Android invalida la pista de audio e intenta crearla de nuevo tres veces, separadas 500 ms. Si no puede, su hilo termina («giving up») y OpenSL ES no vuelve a pedir audio. Godot no recrea el reproductor, y pausar y reanudar no lo recupera | `audio_output.c`: salida propia sobre AAudio que reabre el flujo sin límite de intentos |
| 2 | `PlaybackService` dejaba el primer plano nada más pausar, y también si el motor pasaba un momento por «parado» entre canciones. Android 12+ puede no dejar volver desde segundo plano | Sigue en primer plano 10 min en pausa y 5 s en «parado». «Detener» lo quita al momento |
| 3 | Si se perdía el foco mientras se cargaba una canción, empezaba a sonar encima de la llamada | `PlaybackController` pausa también durante la carga y reanuda al recuperar el foco |

**Cómo funciona la salida.**

- Ofrece a Godot solo la parte de OpenSL ES que usa: motor, mezcla de salida y un reproductor con cola PCM.
- Un hilo propio escribe en AAudio sin bloquear. Ante un error, o si el dispositivo no acepta audio en 3 s, cierra el flujo y
  lo reabre en la salida vigente, con esperas de 50 ms a 1 s.
- Mientras no hay salida no pide audio a Godot, así que la canción no avanza.
- Tras 3 s en pausa cierra el flujo para no gastar batería.
- En Android 7, sin AAudio, delega en la biblioteca del sistema y el arreglo 1 no se aplica.

**Pruebas.** La prueba nativa simula cambio de salida, siete aperturas y cuatro arranques fallidos y un dispositivo congelado: siempre
se recupera y no pierde ni repite muestras. En un emulador de Android 14, con la app en segundo plano, la canción siguió avanzando
tras reiniciar el servidor de audio; a los 14 s de pausar, el servicio seguía en primer plano y «reproducir» reanudó desde el mismo
punto. El emulador iba muy lento, así que no sirve para juzgar cortes breves. No se ha probado en un teléfono ni con Bluetooth o
USB reales.

**Si vuelve a pasar.** «Copiar diagnóstico», sin cerrar la app. «Salida de audio» muestra las reconexiones, y el registro dice si
la pausa la pidió el Bluetooth, la notificación u otra app.

---

## 14. Auditoría de seguridad (1.1.3)

Auditoría de la 1.1.1 y del código nuevo de la 1.1.2: 15 hallazgos, 13 corregidos en la 1.1.3. La app no usa Internet, así que
los riesgos vienen de archivos dañados o maliciosos, de otras apps del teléfono y del proceso de compilación.

| # | Hallazgo | Arreglo |
|---|---|---|
| 1 | El APK se entregaba en modo depuración | Se exporta con `--export-release` y la misma firma |
| 2 | Si fallaban la escritura de etiquetas y la restauración, se borraba la copia de la canción | `OverwriteJournal` conserva copia y diario hasta que la canción se lee intacta |
| 3 | Una carátula pequeña en disco podía ocupar más de 1 GB al abrirla | `ImageProbe.IsSafeToDecode`: máximo 8192 px por lado y 40 megapíxeles. El mismo límite en el plugin |
| 4 | Un OGG con miles de artistas repetidos bloqueaba un lector del escáner | Límites en `TagAccumulator` y `VorbisCommentParser` |
| 5 | Los textos de las etiquetas no tenían tope ni se limpiaban, y una duración imposible desbordaba | `TextSanitizer.Clean` recorta y limpia al leer; `TagAccumulator.ToDuration`: máximo 30 días |
| 6 | Un `.lrc` de 1 MB podía tardar 15 s | `LrcFormat`: marcas de tiempo de 16 caracteres como máximo |
| 7 | Un FLAC dañado retenía el decodificador | `FlacDecoder` abandona tras 256 bloques dañados seguidos |
| 8 | Las listas `.m3u8` gigantes bloqueaban la importación | Máximo 50 000 entradas |
| 9 | ReplayGain infinito o desmesurado | `AudioMath` lo acota entre −60 y +24 dB |
| 10 | Una tubería con nombre `.mp3` (Linux) bloqueaba el escáner | `LibraryScanner` omite lo que mide menos de 128 bytes |
| 11 | Una app podía hacerse pasar por Android Auto con su nombre de paquete | `isTrustedBrowser` exige que sea del sistema o de Google Play |
| 12 | MPRIS aceptaba volúmenes no finitos | `MprisServer` los rechaza |
| 13 | CI y Gradle descargaban herramientas sin comprobar su huella | Acciones fijadas por SHA y huellas de Godot, Gradle y SQLite |
| 14 | **Abierto.** Los binarios de Windows y macOS no llevan firma comercial | Necesita certificados de pago |
| 15 | **Abierto.** Un archivo de hasta 512 MB se carga entero en memoria | Bajar el tope impediría abrir sesiones largas |

**Pruebas.** `Security/MaliciousInputTests.cs`. La salida de audio en C de la 1.1.2 se revisó y pasó `run.sh` con
Address/UB Sanitizer y ThreadSanitizer sin avisos. En un emulador de Android 14 se instala encima de la 1.1.2 y abre con la misma biblioteca.
No se ha probado nada en un teléfono.
