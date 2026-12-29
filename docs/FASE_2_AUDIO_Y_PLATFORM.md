# FASE 2 — Motor de audio, biblioteca y segundo plano

**Entregable:** `Fase2_Audio_Storage_Background.zip`
**Motor:** Godot 4.8 .NET (`Godot.NET.Sdk/4.8.0`) · **Runtime:** .NET 10 · **Lenguaje:** C# 14 · **Android:** plugin v2 Kotlin 2.2 / AGP 8.13.2

> **Revisado para la 1.1.3.** El texto describe el comportamiento actual, salvo §2, que conserva la verificación original de
> la Fase 2. Cambios posteriores:
>
> - 1.0.2: escaneos en cola y carpetas descubiertas con MediaStore.
> - 1.0.4: la `libe_sqlite3.so` de Linux ya no pisa la de Android en el APK.
> - 1.0.5: fundido al saltar de pista y audio que sigue en segundo plano.
> - 1.0.7: reloj de audio, hilo JNI dedicado y notificación con ritmo limitado.
> - 1.0.8: hilos dormidos en pausa y pista siguiente vuelta a enlazar si cambia la cola.
> - 1.1.0: velocidad, temporizador, pistas largas, historial de escucha, carpetas y Android Auto.
> - 1.1.2: salida de audio propia en Android y primer plano durante la pausa (§6.1).
> - 1.1.5: `UpdatePlayback` ya no toma el fin de un FLAC por el del siguiente. Medido grabando la app: [pruebas avanzadas](PRUEBAS_AVANZADAS.md).
> - 1.1.4: las pantallas usan `IPlaybackController`; Storage es un proyecto propio ([capas](ARQUITECTURA_CAPAS.md)).
> - 1.1.1: el escáner da carátula a las pistas que solo tienen la imagen de la carpeta.
>
> El detalle de cada una está en [`FASE_5_PRODUCCION.md`](FASE_5_PRODUCCION.md) §4.

---

## 1. Qué se entrega

| Área | Contenido |
|---|---|
| Audio | Motor con hilo de bombeo propio, gapless, crossfade de potencia constante, EQ de 10 bandas, ReplayGain (pista/álbum, preamp, anti-clipping), espectro FFT Zero-GC, cola con shuffle/repeat, controlador de reproducción con foco de audio |
| Decodificación | Nativa (`AudioStreamMP3`, `AudioStreamOggVorbis`, `AudioStreamWAV`) + decodificador **FLAC en C# puro** en streaming (`RingBuffer<float>` → `AudioStreamGenerator`) |
| Biblioteca | SQLite (`Microsoft.Data.Sqlite` 10.0.16) en WAL con índices y FTS5, escáner multihilo con `Channel<T>`, lector de metadatos FLAC/Ogg/WAV/MP3 |
| Ficheros | Borrar (a la papelera en desktop), mover y renombrar con saneado, sin sobrescribir nunca, arrastrando el `.lrc`; Android 10+ con MediaStore y diálogo de consentimiento |
| Ajustes | `settings.json` con escritura atómica, tolerante a corrupción |
| Android | Plugin v2 Kotlin: `ForegroundService` `mediaPlayback`, `MediaSessionCompat`, notificación con carátula, botones y barra de progreso, AVRCP/auriculares, AudioFocus, `BECOMING_NOISY`, permisos, MediaStore, volúmenes/SD, `libe_sqlite3.so` |
| Desktop | Teclas multimedia globales (Windows `RegisterHotKey`, Linux MPRIS 2), teclas con ventana enfocada (todas), icono de bandeja (`StatusIndicator`) |
| Diagnóstico | Escena `scenes/Diagnostics/AudioSmokeTest.tscn`: prueba de extremo a extremo sin UI |

## 2. Verificación realizada

| Comprobación | Resultado |
|---|---|
| `dotnet build` Debug y ExportRelease | 0 errores, 0 warnings (`AnalysisLevel=latest-recommended`, `WarningsAsErrors=nullable`) |
| Plugin Android: `./gradlew :plugin:assembleRelease :plugin:assembleDebug` con Android SDK 36 real | **BUILD SUCCESSFUL**, 0 warnings de Kotlin; `lintRelease` sin errores ni avisos (solo una sugerencia `-ktx`) |
| AAR generado | `classes.jar` + `jni/{arm64-v8a,armeabi-v7a,x86,x86_64}/libe_sqlite3.so` |
| Decodificador FLAC frente a `flac -d` (9 ficheros: 8/16/24/32 bit, mono, 5.1, bloques variables, sin seektable) | Bit-exacto en todos; seek exacto; frame corrupto resincronizado; truncado y basura → error controlado |
| Decodificación FLAC en régimen estable | 0 B asignados por bloque, 100–600× tiempo real |
| Prueba de humo en Godot 4.8 real (headless) | Escaneo + 4 formatos (WAV 22 kHz mono, MP3, Ogg 48 kHz, FLAC con carátula) reproducidos en cola con transiciones automáticas; **0 recolecciones gen0** durante la reproducción; 0 fugas en ObjectDB al salir |
| MPRIS en un bus D-Bus real (`dbus-run-session`) | `GetAll`, `Get`, introspección, `Next`, `Seek`, `Set Volume` y error de método desconocido correctos |
| 27 pruebas de almacenamiento (consola sobre `Core`+`Utils`+`Metadata`+`Storage`) | 27/27 OK: ajustes, metadatos, escáner incremental, `.nomedia`, poda, SD expulsada, FTS, operaciones de fichero |
| Rendimiento con **50.000 pistas** | Inserción 3,7 s (lotes de 1.000); búsqueda FTS `"luna fue"` 15 ms; página en offset 25.000 ordenada por artista 1 ms; firmas para escaneo incremental 156 ms |

Salida real de la prueba de humo:

```
[Storage] Scan completed in 0.047s: files=5 added=4 updated=0 removed=0 errors=1
[General] SMOKE: [1] Seno MP3 · Artista A · Mp3 44100Hz 2ch 6.03s · RG=NaN · art=True
[General] SMOKE:   carátula Jpeg 300x300 766 bytes
[General] SMOKE: [2] Seno OGG · Artista B · OggVorbis 48000Hz 2ch 5.00s · RG=-3.5 · art=False
[General] SMOKE: [3] Seno FLAC · Artista C · Flac 44100Hz 2ch 5.00s · RG=NaN · art=True
[General] SMOKE: pista iniciada id=4 índice=-1 automática=True
[General] SMOKE: GC gen0 durante la reproducción=0
[General] SMOKE OK (4 pistas reproducidas)
```

**No verificado en esta fase (requiere hardware):** reproducción en un dispositivo Android real
(segundo plano con pantalla apagada, notificación, Bluetooth, diálogos de MediaStore), teclas
globales en Windows y bandeja en Windows/macOS. El código usa solo APIs documentadas y compila
contra el SDK real, pero la validación en dispositivo queda para la Fase 5.

## 3. Motor de audio

### 3.1 Arquitectura

```
                 ┌─────────────── hilo "MonshouNoMusic.AudioPump" (independiente de _Process) ───────────────┐
 UI / teclas ──► │ EngineCommandQueue ─► estado (Voice actual / siguiente / saliente) ─► fundidos, gapless │
 MediaSession    │        │                                  │                                            │
                 │        ▼                                  ▼                                            │
                 │  AudioStreamPlaybackPolyphonic      ManagedOutputChannel (1 por frecuencia)            │
                 │  (MP3 / Ogg / WAV nativos)          AudioStreamGenerator ◄─ RingBuffer ◄─ DecodeWorker │
                 └────────────────────────────────────────────────────────────────────────────────────────┘
                                         │
                       Bus "Music": Amplify (preamp) → EQ10 → HardLimiter (-0.3 dB) → SpectrumAnalyzer
                                    → PitchShift (activo solo con velocidad ≠ 1× y «Mantener el tono») → Master
```

- **Hilo propio.** El motor no depende de `_Process`: en Android, cuando la actividad pasa a
  segundo plano Godot detiene su bucle principal, pero el bombeo sigue y las APIs que usa
  (`AudioStreamPlaybackPolyphonic.PlayStream/StopStream/SetStreamVolume`,
  `AudioStreamGeneratorPlayback.PushBuffer/GetFramesAvailable`) son seguras desde otros hilos.
- **Voces nativas.** Un único `AudioStreamPolyphonic` (6 voces) reproduce MP3/Ogg/WAV cargados con
  `LoadFromBuffer`. La posición se calcula con un reloj de audio que no avanza mientras el driver no
  mezcla (`AudioServer.GetTimeSinceLastMix`, 1.0.7).
- **Voces gestionadas (FLAC).** `DecodeWorker` mantiene ~2 s decodificados por fuente en un
  `RingBuffer<float>`; el bombeo empuja al generador de la frecuencia de la pista (44,1/48/88,2/96/
  176,4/192/32/22,05 kHz) sin remuestrear. Otras frecuencias se remuestrean a 48 kHz en el hilo de
  decodificación (`LinearResampler`).
- **Adelanto limitado a 100 ms.** `AudioStreamGeneratorPlayback.ClearBuffer()` falla mientras el
  generador suena (`Condition "active" is true`, comprobado en Godot 4.8), así que el motor nunca
  vacía el generador: limita lo encolado a 100 ms (multiplicados por la velocidad, 1.1.0) y, en seek/stop, añade un fundido de 15 ms
  (`PushFadeOutTail`) tras lo encolado para evitar clics.

### 3.2 Transiciones

| Caso | Comportamiento |
|---|---|
| FLAC → FLAC misma frecuencia, gapless | **Exacto a la muestra** (desde la 1.1.5; hasta entonces un fallo dejaba unos 75 ms de silencio): la siguiente fuente continúa en el mismo bloque del mismo generador |
| Resto (nativo ↔ nativo, nativo ↔ FLAC, FLAC de distinta frecuencia) | Arranque programado con espera activa en los últimos ms; precisión del orden de un bloque de mezcla de Godot (≈5–20 ms según dispositivo) |
| Crossfade (0–12 s) | Curva de potencia constante (seno/coseno) entre voz saliente y entrante; ganancia aplicada por bloque con rampa |
| Salto manual (siguiente, anterior, tocar otra) | La que sonaba baja en 0,35 s y la nueva entra en 80 ms (1.0.5) |
| Pausa / reanudación / seek | Fundidos de 40 / 60 / 15 ms |

La pista siguiente se solicita al controlador 30 s antes del final (`OnNextTrackRequested`) para
que esté cargada y decodificada a tiempo.

### 3.3 ReplayGain y volumen

Modos `Off`, `Track`, `Album` y `Smart` (`ReplayGainMode`; `Smart` usa la ganancia de álbum si el fichero la tiene y si no la de pista) con preamp y prevención de clipping por
pico. Se aplica por voz (ganancia base). El volumen del usuario, el mute y el *ducking* por foco
de audio se aplican al bus `Music`. El limitador final evita saturación con EQ agresivos.

### 3.4 EQ y espectro

- `GodotEqualizer`: `AudioEffectEQ10` (31 Hz–16 kHz) con los preajustes de `Core/Domain/EqualizerPresets` (Bass, Treble,
  Vocal, Rock, Electronic, Classical, Loudness, Flat) y preamp (`AudioEffectAmplify`). Desactivado
  por defecto (cero coste).
- `SpectrumProvider`: 48 bandas logarítmicas 30 Hz–16 kHz sobre
  `AudioEffectSpectrumAnalyzerInstance.GetMagnitudeForFrequencyRange`, con ataque 25 ms y
  caída 180 ms. `ReadMagnitudes(Span<float>, delta)` no asigna: apto para 60/120 FPS.

### 3.5 Controlador y cola

`PlaybackController` une cola, motor, biblioteca y sesión del sistema: reproducir cola, siguiente,
anterior (reinicia si han pasado más de 3 s), seek, estadísticas de reproducción, y reacciones de
foco: *ducking* al 20 %, pausa/reanudación en pérdidas temporales, pausa en pérdida permanente o al
desconectar auriculares. `PlaybackQueue` es thread-safe, con shuffle que mantiene la pista actual
y modos de repetición.

### 3.6 Velocidad, temporizador y pistas largas (1.1.0)

- **Velocidad** (`IPlaybackSpeedControl`, implementado por `AudioOutputGraph`): 0,5× a 2× con `PitchScale` en todos los
  reproductores. «Mantener el tono» activa `AudioEffectPitchShift` con el factor inverso.
- **Temporizador:** `PlaybackController.StartSleepTimer`, `SleepAtEndOfTrack` y `CancelSleepTimer`. Fundido de 6 s y pausa.
- **Pistas largas:** las de 10 minutos o más guardan su posición en `track_resume` y se retoman al elegirlas.

## 4. Biblioteca

### 4.1 SQLite

`SqliteLibraryRepository` (fichero `library.db` en el directorio de datos):

- `journal_mode=WAL`, `synchronous=NORMAL`, `foreign_keys=ON`, `quick_check` al abrir y migración
  por `user_version`.
- Tablas `folders`, `tracks` (columnas `sort_*` sin artículos y `search_key` normalizado),
  `playlists`, `playlist_items`; índices por artista/álbum/título/género/año/carpeta/fecha.
- Esquema v2 (1.1.0): añade `play_history` (una fila por reproducción) y `track_resume`. La migración desde v1 es automática;
  una versión anterior de la app no abre una base v2.
- `RecordPlayAsync` y `SetFavoriteAsync` cambian solo su campo (1.0.8). `GetListeningStatsAsync` calcula las estadísticas y
  `GetGroupsAsync` agrupa por álbum, artista, género o carpeta.
- Búsqueda: FTS5 de contenido externo sincronizado por triggers; cada palabra se cita y se busca
  por prefijo (`"luna"* "fue"*`), por lo que la entrada del usuario nunca se interpreta como SQL ni
  como sintaxis FTS.
- Consultas paginadas que escriben ids en un `Memory<TrackId>` del llamador (la lista virtualizada
  de la Fase 4 solo materializa filas visibles). `ORDER BY` solo desde una lista blanca.
- Un único escritor (`SemaphoreSlim`); lecturas concurrentes gracias a WAL.

### 4.2 Escáner (`LibraryScanner`)

```
Enumerador (1) ──Channel<ScanItem>(1024)──► Lectores de metadatos (N = núcleos-1, máx. 4) ──Channel<Track>──► Escritor por lotes (256)
```

- Respeta `.nomedia`, omite carpetas inaccesibles, enlaces simbólicos/puntos de reparse y ficheros
  de sistema.
- Incremental: si tamaño + fecha de modificación coinciden con la BD, no relee el fichero.
- Poda pistas cuyo fichero ya no existe **solo** si la raíz de su carpeta está accesible: una SD
  expulsada o un disco USB desconectado no vacía la biblioteca.
- Progreso con límite de 4 Hz por `DeferredScanProgress` (Zero-GC hacia la UI). Cancelable.
- Detecta `.lrc` con el mismo nombre.
- Los escaneos se encolan: pedir uno mientras corre otro ya no lo descarta (1.0.2).
- En Android, `MusicDirectoryDiscovery` consulta MediaStore para vigilar las carpetas con audio de todos los volúmenes (1.0.2).

### 4.3 Lector de metadatos (`BasicMetadataReader`)

Formato detectado por contenido, no por extensión. Nunca lanza ante ficheros corruptos.

| Formato | Lee |
|---|---|
| FLAC | STREAMINFO (frecuencia, canales, bits, duración exacta), Vorbis Comments, PICTURE; FLAC con ID3 antepuesto |
| Ogg Vorbis | Cabecera de identificación, comentarios reensamblados entre páginas, duración por última granule position, `METADATA_BLOCK_PICTURE` |
| WAV | `fmt ` (incl. extensible), `data` (incluso con tamaño 0/0xFFFFFFFF), `LIST/INFO`, chunk `id3 ` |
| MP3 | ID3v2.2/2.3/2.4 en streaming (salta APIC sin leerlo, unsynchronisation, data-length indicator), ID3v1 de respaldo, duración por Xing/Info, VBRI o CBR |

Tags: título, artista(s), artista del álbum, álbum, género (incl. códigos ID3v1), compositor,
comentario, letra, año, pista/total, disco/total y `REPLAYGAIN_*` (Vorbis y `TXXX`).
Carátula: embebida (preferencia portada frontal) o `cover/folder/front.jpg|png|webp` de la carpeta,
devuelta en un buffer de `ArrayPool`. Desde la
1.1.1 el escáner también las tiene en cuenta (`FolderArtwork`). La escritura de tags y la caché LRU de texturas son de la Fase 3.

### 4.4 Ajustes (`JsonSettingsStore`)

`Utf8JsonWriter`/`JsonDocument` sin reflexión (seguro con trimming en Android), escritura con
`AtomicFile` (temporal + `File.Replace`). Valores fuera de rango se acotan; un fichero corrupto se
aparta como `settings.json.corrupt` y se usan valores por defecto.

## 5. Gestión de ficheros

`FileOperationService` (validación, BD y eventos) + `IPlatformFileGateway` (operación física):

1. Sanea el nombre (`PathSanitizer`: caracteres inválidos, nombres reservados de Windows, longitud).
2. **Nunca sobrescribe**: si el destino existe devuelve `DestinationExists`.
3. Ejecuta la operación física según plataforma.
4. Mueve/renombra el `.lrc` asociado.
5. Solo si el fichero se movió/borró, actualiza la BD y publica `FileOperationCompletedEvent` y
   `LibraryChangedEvent`.

La UI (Fase 4) debe pedir confirmación antes de borrar (`AppSettings.ConfirmBeforeDelete`).

| Plataforma | Borrar | Mover / renombrar |
|---|---|---|
| Windows / Linux / macOS | `OS.MoveToTrash` (recuperable; no borra definitivamente si no hay papelera, salvo opción explícita) | `File.Move` sin sobrescritura (entre volúmenes copia + borra); cambio solo de mayúsculas soportado |
| Android ≤ 9 | Directo con `WRITE_EXTERNAL_STORAGE` + MediaScanner | Directo + MediaScanner |
| Android 10 | `ContentResolver.delete`; si el fichero es de otra app, `RecoverableSecurityException.userAction` → diálogo → reintento | `update(DISPLAY_NAME / RELATIVE_PATH)` con el mismo mecanismo |
| Android 11–15+ | `MediaStore.createDeleteRequest` (el sistema borra al aceptar) | `MediaStore.createWriteRequest` → reintento de `update` |

Mover en Android 10+ solo es posible dentro del mismo volumen y hacia colecciones estándar
(`Music/`, `Podcasts/`, `Audiobooks/`, `Ringtones/`, `Alarms/`, `Notifications/`, `Recordings/`,
`Download/`); fuera de ellas se devuelve `InvalidArgument`. Es una restricción de Android, no del
reproductor. No se pide `MANAGE_EXTERNAL_STORAGE` (Google Play lo rechaza para reproductores).

## 6. Plugin Android v2 (`android-plugin/`)

```
android-plugin/
├── build.gradle.kts, settings.gradle.kts, gradle.properties, gradlew(.bat), gradle/wrapper/
└── plugin/
    ├── build.gradle.kts           # compileSdk 36, minSdk 24, Java 17, godot 4.8.0.stable (compileOnly)
    ├── consumer-rules.pro
    └── src/main/
        ├── AndroidManifest.xml    # permisos, PlaybackService (mediaPlayback), MediaButtonReceiver, meta-data v2
        ├── cpp/                   # audio_output.c → libOpenSLES.so propia sobre AAudio (1.1.2)
        ├── res/drawable/*.xml     # iconos vectoriales de la notificación
        ├── res/values/strings.xml
        └── java/com/monshounomusic/android/
            ├── MonshouNoMusicPlugin.kt     # singleton "MonshouNoMusicAndroid": métodos @UsedByGodot y señales
            ├── PlaybackService.kt       # MediaBrowserServiceCompat + MediaSessionCompat + notificación MediaStyle
            ├── PlaybackHub.kt           # estado compartido plugin ↔ servicio
            ├── AudioFocusController.kt  # AudioFocusRequestCompat
            ├── MediaStoreHelper.kt      # búsqueda, borrar/renombrar/mover, consentimiento, MediaScanner
            ├── StorageVolumesHelper.kt  # memoria interna, SD, USB OTG
            ├── AudioOutput.kt           # carga la salida de audio propia antes que Godot (1.1.2)
            └── Codes.kt                 # códigos compartidos con C#
```

Pegamento de exportación en `addons/MonshouNoMusicAndroid/` (`plugin.cfg` + `export_plugin.gd`), ya
habilitado en `project.godot`. Es el único GDScript del proyecto: Godot exige un
`EditorExportPlugin` para empaquetar AARs y es código exclusivo del editor (no se exporta).
Los AAR precompilados se incluyen en `addons/MonshouNoMusicAndroid/bin/{debug,release}/`.

### 6.1 Segundo plano: cómo sigue sonando con la pantalla apagada

1. Al reproducir, C# llama a `startPlaybackService()` y `setKeepAudioAlive(true)`.
2. `PlaybackService` entra en primer plano (`FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK`), toma un
   `PARTIAL_WAKE_LOCK` y activa la `MediaSessionCompat`.
3. Godot, en `onPause`, encola `GodotLib.focusout()`, que pausa su driver OpenSL. El plugin encola
   **después** `GodotLib.focusin()` en el hilo de render (en `onMainPause` vía post al looper y en
   `onMainStop`), lo que reanuda el driver (comportamiento verificado en el código fuente de
   Godot 4.8: `GodotGLRenderView.onActivityPaused` y `os_android.cpp`).
4. El hilo de bombeo C# sigue alimentando las voces. `AndroidMediaSessionBridge` guarda el último estado y lo envía desde un
   único hilo JNI (`AndroidJniThread`); el servicio publica como mucho una notificación cada 300 ms (1.0.7).
5. Los comandos de la notificación/auriculares/Bluetooth llegan como señales en el hilo de Godot,
   que sigue procesando eventos encolados, y se publican de forma síncrona en
   `AppEventHub.MediaCommands` (no por la cola diferida, porque `_Process` no corre en segundo plano).

6. En pausa el servicio sigue en primer plano 10 min, y 5 s si el motor queda «parado» sin que el usuario lo pida (1.1.2).
7. El driver OpenSL de Godot habla con la `libOpenSLES.so` del plugin, que escribe con AAudio y se reconecta sola al cambiar de
   salida (1.1.2). Causas y diseño en [`MANUAL_TECNICO.md` §13](MANUAL_TECNICO.md#13-paradas-con-salida-de-audio-externa-112).

### 6.2 Contrato C# ↔ Kotlin

| Método | Descripción |
|---|---|
| `getApiLevel()`, `getDisplayDensity()`, `getNativeLibraryDir()`, `getApkPath()`, `getSqliteLoadError()`, `getAudioOutputInfo()` (1.1.2), `openAppSettings()`, `moveTaskToBack()` | Sistema |
| `startPlaybackService()`, `stopPlaybackService()`, `setKeepAudioAlive(bool)` | Servicio |
| `updateMetadata(title, artist, album, durationMs, artworkBytes)` | Notificación / pantalla de bloqueo (carátula reducida a ≤ 512 px) |
| `updatePlaybackState(state, positionMs, speed)` | Estado y barra de progreso |
| `provideChildren(…)`, `notifyCatalogChanged(…)` | Catálogo de Android Auto (1.1.0) |
| `requestAudioFocus()`, `abandonAudioFocus()` | Foco |
| `getAudioPermissionStatus()`, `requestAudioPermission()` | `READ_MEDIA_AUDIO` / `READ_EXTERNAL_STORAGE` + `POST_NOTIFICATIONS` |
| `getStorageVolumes()`, `queryMediaStoreAudio(offset, limit)` | Volúmenes y colección de audio (JSON) |
| `findMediaStoreEntry(path)`, `getMediaPath(uri)`, `deleteMedia`, `renameMedia`, `moveMedia`, `overwriteMedia`, `requestWriteConsent`, `requestDeleteConsent`, `scanFiles` | MediaStore |

| Señal | Argumentos |
|---|---|
| `media_command` | `command:int, source:int, argSeconds:double` (`MediaCommand`, `MediaCommandSource`) |
| `audio_focus_changed` | `change:int` (`AudioFocusChange`, incluye `BecomingNoisy`) |
| `permission_result` | `status:int` (`PermissionStatus`) |
| `consent_result` | `requestId:int, granted:bool` |
| `service_state_changed` | `running:bool` |
| `browse_request` | `requestId:int, parentId:string` (Android Auto pide una lista) |
| `play_request` | `kind:int, value:string` (Android Auto elige una canción o pide por voz) |

### 6.2.1 Android Auto (1.1.0, sin probar en un coche ni en el simulador)

`PlaybackService` está exportado para que Android Auto pueda conectarse, e `isTrustedBrowser` limita quién ve el catálogo.
`MediaBrowseCatalog` (C#, sin dependencias de Android) construye las listas: 500 canciones y 1 000 grupos como máximo.
`AndroidAutoBridge` une ambas partes. La app debe estar abierta en el teléfono, porque el audio lo produce Godot.

### 6.3 SQLite en Android

`Microsoft.Data.Sqlite` usa SQLitePCLRaw, cuyo paquete nativo no trae binarios Android para
`net10.0`. La tarea Gradle `extractSqliteNatives` descarga el paquete oficial
`SQLitePCLRaw.lib.e_sqlite3.android` 2.1.14 (la misma versión que usa Microsoft.Data.Sqlite
10.0.16) desde nuget.org y mete `libe_sqlite3.so` de las 4 ABIs en el AAR.
`AndroidSqliteBootstrap` registra un `DllImportResolver` que la carga desde `nativeLibraryDir`
antes de abrir la base de datos.

### 6.4 Compilar el plugin y exportar

```bash
cd android-plugin
echo "sdk.dir=/ruta/a/Android/Sdk" > local.properties   # o ANDROID_HOME
./gradlew :plugin:assembleDebug :plugin:assembleRelease   # copia los AAR a addons/MonshouNoMusicAndroid/bin/
```

Desde la 1.1.2 el plugin compila código C: necesita el NDK 29.0.14206865 y CMake 3.22.1 del SDK Manager.

En Godot: *Proyecto → Instalar plantilla de compilación de Android*, y en el preset Android activar
**Use Gradle Build** (obligatorio para plugins v2 con AAR). Versiones fijadas: `androidx.media`
1.7.0 y `androidx.core` 1.17.0, las últimas compatibles con la toolchain de Godot 4.8
(`androidx.core` 1.18+ exige compileSdk 37/AGP 9 y `androidx.media` 1.8 marca `MediaSessionCompat`
como obsoleto).

## 7. Desktop

| Plataforma | Teclas multimedia | Bandeja |
|---|---|---|
| Windows | **Globales** con `RegisterHotKey` en un hilo con cola de mensajes propia (funcionan minimizado). Si otra app ya tiene una tecla, se registra en el log y esa tecla sigue funcionando con la ventana enfocada | `StatusIndicator` + `PopupMenu` (Reproducir/Pausar, Siguiente, Anterior, Mostrar, Salir) |
| Linux | **Globales** vía MPRIS 2 (`org.mpris.MediaPlayer2.monshounomusic`): GNOME, KDE, XFCE, `playerctl`, applets y pantalla de bloqueo. Sin bus de sesión se degrada a teclas con ventana enfocada | `StatusIndicator` no está implementado en Linux en Godot 4.8; el control externo lo cubre MPRIS |
| macOS | Con la ventana enfocada (`Key.Mediaplay/Medianext/…`). Las teclas globales requieren `MPRemoteCommandCenter` (Objective-C), fuera de C# puro sin binarios nativos | `StatusIndicator` (barra de menús) |

## 8. Composición (`AppBootstrap`)

`_EnterTree`: plataforma, logger, dispatcher, eventos. `_Ready`: plugin Android (o integración
desktop), ajustes, repositorio, lector de metadatos, `DecodeWorker`, grafo de audio, motor, cola,
EQ, espectro, sesión multimedia, permisos, gateway de ficheros, volúmenes, controlador, escáner y
servicio de ficheros. En segundo plano: carga ajustes, abre la BD, añade carpetas por defecto si no
hay ninguna (Música del usuario / `XDG_MUSIC_DIR` en escritorio; en Android, las que indique MediaStore) y lanza el escaneo
incremental. En Android, el primer escaneo espera a que se conceda el permiso de lectura.
El apagado cancela el escaneo y libera los servicios en orden inverso al registro; el grafo de
audio deja drenar al `AudioServer` para no dejar fugas.

## 9. Probar

```bash
dotnet build
godot --headless res://scenes/Diagnostics/AudioSmokeTest.tscn   # código de salida 0 = OK
```

La prueba de humo usa la biblioteca real (carpeta Música del usuario): escanea, lista pistas y
carátulas, y reproduce todo saltando al final de cada pista para forzar transiciones.

## 10. Límites conocidos

- Gapless exacto a la muestra solo entre FLAC de igual frecuencia; en el resto la precisión es la
  del bloque de mezcla de Godot (no hay API pública para encadenar streams nativos distintos).
- Tras un seek pueden oírse hasta 100 ms de audio previo (terminados en fundido): `ClearBuffer`
  no es utilizable con el generador activo.
- macOS: teclas multimedia solo con la ventana enfocada.
- MPRIS informa siempre de velocidad 1× (`Rate`), aunque se cambie en la app.
- En Android 12+, si el sistema bloquea iniciar el servicio desde segundo plano (sin interacción
  del usuario), la notificación se muestra igualmente pero sin primer plano; se reintenta al
  siguiente comando de reproducción.
- La carátula de la notificación se añadió en la Fase 3 (`PlaybackController.ArtworkReader`).

## 11. Siguiente fase

Fase 3: escritura atómica de tags (ID3v2/Vorbis/FLAC), editor/recortador de carátulas, caché LRU
de `ImageTexture`, letras `.lrc` y playlists (manuales, inteligentes, `.m3u8`).
