# FASE 5 — QA, seguridad y builds de producción

**Monshou No Music 1.1.5** · Godot 4.8 .NET (4.8.stable.mono.official.6b1d9928d) · C# 14 / .NET 10 · renderer `gl_compatibility`

Esta fase cierra el proyecto. Incluye una suite de pruebas sobre el código de producción real y
fuzzing de todos los parsers de datos externos. También incluye una auditoría de seguridad,
benchmarks de memoria que hacen fallar el build si un hot-path asigna, presets de exportación
verificados exportando de verdad las cinco plataformas, y CI. El manual de referencia está en
[`MANUAL_TECNICO.md`](MANUAL_TECNICO.md).

> **Cómo leer este documento.** Los §4.1 a §4.14 son el diario de cada versión y conservan las cifras de su momento. El
> resto describe la 1.1.5. Los fallos de la 1.1.0 y su arreglo están en [`MANUAL_TECNICO.md` §12](MANUAL_TECNICO.md#12-fallos-de-la-110-corregidos-en-la-111),
> y el resumen por versiones, en [`CHANGELOG.md`](../CHANGELOG.md).

---

## 1. Resumen de resultados

| Verificación | Resultado |
|---|---|
| Pruebas xUnit (unitarias, integración, fuzzing, seguridad) | **712/712** (1.1.5; 279 en la 1.1.4, 265 en la 1.1.3, 246 en la 1.1.2, 245 en la 1.1.1, 244 en la 1.1.0, 230 en la 1.0.9 y la 1.0.8, 223 en la 1.0.7, 222 en la 1.0.6, 221 en la 1.0.5, 220 en la 1.0.2, 216 en la 1.0.0) en Release (~7 s). Más de 30 ejecuciones completas, 10 de ellas con 2 núcleos saturados por otra carga, y 3 tras extraer el ZIP limpio. Una ejecución anterior falló una vez sin poder reproducirse; después se endurecieron las pruebas sensibles al tiempo (§3) |
| Benchmarks Zero-GC (23 hot-paths) | **0 B/op en los 23**, 0 recolecciones gen0; `OK: 0 violaciones Zero-GC` |
| `UiSmokeTest` en el motor (con ventana y `--headless`) | **33/33** (1.1.5): los 24 de la Fase 4, los de entrada táctil sintética y los añadidos después |
| `UiClickTest` en el motor (desde la 1.0.1): la app real manejada con clics y con el dedo | **123/123** (de la 1.1.1 a la 1.1.5; 115 en la 1.1.0, 80 en la 1.0.7, 75 en la 1.0.6, 55 en la 1.0.5, 47 en la 1.0.4, 40 en la 1.0.3 y 35 en la 1.0.1). Con el código 1.0.0 falla en 8 comprobaciones (§4.1). Sin los arreglos táctiles de la 1.0.2 falla en 2 (§4.2) |
| Salida de audio de Android (`android-plugin/tests-native/run.sh`, 1.1.2) | 0 fallos contra un AAudio simulado: normal, con ThreadSanitizer y con Address/UB Sanitizer |
| `AudioSmokeTest` / `MetadataSmokeTest` | OK / OK |
| Diferenciales, grabación de la app, AFL++, ASan/UBSan y mutación | [`PRUEBAS_AVANZADAS.md`](PRUEBAS_AVANZADAS.md) |
| Compilación Godot `Debug` y `ExportRelease` | 0 avisos, 0 errores con `-warnaserror` |
| Exportación real con `export_presets.cfg` | En la 1.0.0: Linux ✔ (ejecutado), Windows ✔, macOS universal ✔, APK ✔, AAB ✔. Desde entonces solo se entrega el APK |
| Fallos reales encontrados y corregidos | §4 a §4.15 |
| Fallos abiertos | Falta confirmar en un teléfono el arreglo de §4.12 |

Cifras del 28 de diciembre de 2026 sobre el código de la 1.1.5, en Linux. Los tiempos de §7 son de la 1.1.0; repetidos en la 1.1.4, los
23 siguen en 0 B.

---

## 2. Qué se entrega

```
tests/
  .gdignore                         ← Godot ignora la carpeta (no entra en el .pck)
  SharedSources.props               ← proyectos y fuentes de producción que usan pruebas y benchmarks
  MonshouNoMusic.Quality.sln        ← solución solo de calidad (la del juego sigue siendo MonshouNoMusic.sln)
  Fixtures/
    generate_fixtures.sh            ← regenera todas las muestras con ffmpeg + flac (reproducible)
    Flac/  s8 m16 s16 s16_0 s16_bs s16_noseek s24 s32 c6 (.flac + PCM .raw de referencia),
           s16_corrupt.flac, s24_trunc.flac
    FlacMatrix/ TagMatrix/          ← variantes poco comunes, con lo esperado según programas de referencia (1.1.5)
    Library/Album  01.mp3 02.ogg 03.flac 04.wav corrupto.mp3 · Library/Oculto (.nomedia)
    cover300.jpg cover64.jpg
  MonshouNoMusic.Tests/             ← xUnit 2.9.3 · Microsoft.NET.Test.Sdk 18.13.0 · coverlet 10.1.1
    Support/TestSupport.cs          ← TempDir, Fixtures, Alloc.Measure, DirectGateway, TrackFactory
    Architecture/ Core/ Utils/ Audio/ Metadata/ Storage/ UI/ Security/
  Differential/                     ← comparación con libFLAC, FFmpeg y Mutagen, y grabación de la app (1.1.5)
  MonshouNoMusic.Fuzz/ FuzzTargets/ ← objetivos de AFL++ con SharpFuzz (1.1.5)
  MonshouNoMusic.Benchmarks/        ← consola: tabla Markdown + código de salida ≠ 0 si un hot-path asigna
export_presets.cfg                  ← Windows Desktop, Linux, macOS, Android APK, Android AAB
.github/workflows/ci.yml            ← pruebas + benchmarks, build Godot + pruebas de humo, exportación en etiquetas
docs/FASE_5_PRODUCCION.md           ← este documento
docs/MANUAL_TECNICO.md              ← manual técnico definitivo
docs/ARQUITECTURA_CAPAS.md          ← separación en proyectos y reglas de dependencia (1.1.4)
docs/MANUAL_USUARIO.md              ← manual de usuario con capturas
docs/capturas/                      ← capturas de la 1.1.0 y su índice
CHANGELOG.md                        ← cambios por versión
```

Cambios en el proyecto principal en la 1.0.0:

- `MonshouNoMusic.csproj` pasa a la versión `1.0.0` y excluye `tests/**`, porque Godot.NET.Sdk
  compila todos los `*.cs` del árbol.
- `project.godot` pasa a la versión `1.0.0`.
- `.gitignore` añade `build/`.
- `UiSmokeTest` gana la sección de entrada sintética (§6.3) que la Fase 4 dejó pendiente.

### 2.1 Qué código prueban

Desde la 1.1.4, `SharedSources.props` combina dos vías, y ninguna es una copia:

- **Core, Utils, Storage y Metadata:** se referencian sus proyectos, así que se prueban los mismos ensamblados que usa la
  app. Los tipos `internal` se abren a las pruebas con `InternalsVisibleTo`.
- **Audio, Platform y UI:** están en el proyecto Godot, que no se carga sin el motor. Sus ficheros sin Godot
  (Audio/Decoding, la cola y el controlador, la plataforma de escritorio pura y la lógica pura de la UI) se compilan
  desde el original con `<Compile Include=… LinkBase=…>`.

Las pruebas no necesitan el motor ni GodotSharp. Lo que necesita nodos se prueba dentro del motor con las
escenas `scenes/Diagnostics/*SmokeTest.tscn`.

---

## 3. Suite de pruebas

| Área | Pruebas | Qué cubre |
|---|---:|---|
| Arquitectura | 11 | Referencias permitidas de cada capa (`.csproj` y ensamblado) y capas prohibidas en UI, Audio y Platform ([capas](ARQUITECTURA_CAPAS.md)) |
| Core | 49 | Primitivas contra su equivalente de .NET con miles de operaciones al azar; Preajustes del ecualizador; `RingBuffer` (redondeo a potencia de 2, wraparound, SPSC con 2 M elementos, 0 B); `ValueStringBuilder`; pools; `FixedText256`; `EventChannel` (0 B, desuscripción durante la publicación); `DeferredEventChannel` (concurrente, desbordamiento); `Result`; `ServiceRegistry`; `Logger` (productor 0 B, mensajes formateados); rotación de `FileLogSink` |
| Utils | 62 | `TimeFormatter`, `DurationLabelCache`, `PathSanitizer` (traversal, nombres reservados de Windows, longitud), `SearchNormalizer`, `TextSanitizer`, vectores FNV-1a, `AudioFormatSniffer`, `AtomicFile`, `PathUtils.IsUnderRoot` (con `..`), `SafeFileProbe`, `AudioMath`, `RateLimiter`, `MonotonicClock` |
| Audio | 152 | Decodificador FLAC **bit a bit** contra el PCM de la herramienta oficial (8/16/24/32 bits, mono, estéreo y 5.1, tamaños de bloque, sin seektable); seek exacto a la muestra; bucle de decodificación con 0 B; ficheros dañados; CRC8/CRC16; `BitReader`; `LinearResampler` (longitud, DC, continuidad entre bloques, 0 B); `StereoMapper`; `ManagedSource` + `DecodeWorker`; `PlaybackQueue` (repetición, aleatorio, insertar a continuación, mover y quitar, acceso concurrente); `PlaybackController` (anterior/reinicio a 3 s, AudioFocus/ducking/auriculares, comandos multimedia, saltar pistas fallidas, parar tras 10 fallos, gapless y estadísticas); temporizador, velocidad, pistas largas y catálogo de Android Auto (1.1.0) |
| Metadata | 352 | Matriz de 89 archivos con etiquetas poco comunes, comparada con Mutagen y FFprobe; Lector MP3/Ogg/FLAC/WAV; escritura **en sitio y vía Scoped Storage** en los 4 formatos con relectura; audio FLAC intacto bit a bit tras dos ediciones; carátula; entrada corrupta rechazada y sin tocar; restauración si la sobrescritura no se verifica; **recuperación al arrancar** de una escritura interrumpida (diario + `.bak`); sanitizador; LRC; recorte de carátula |
| Storage | 25 | Ajustes (ida y vuelta, cuarentena `.corrupt`, valores acotados, UTF-8 inválido, fichero de 5 MB); escáner (incremental, modificado, borrado, SD expulsada, **bucles de symlinks**); FTS5 con entrada maliciosa; agrupaciones; renombrar, mover y borrar; **renombrado que intenta salir de la carpeta**; renombrado solo de mayúsculas en Linux; editor de metadatos con BD, FTS e invalidación de carátulas; letras; playlists manuales e inteligentes; M3U8 export/import; M3U de 16 MB+; 50 000 pistas en < 200 ms; volúmenes de escritorio; carpetas, estadísticas por periodo y paso del esquema v1 al v2 (1.1.0); carátula de carpeta (1.1.1) |
| UI (lógica pura) | 30 | `ColorMath` (HSL ida y vuelta en 2000 colores, contraste ≥ 3:1 garantizado); paletas WCAG; color dominante (0 B); `LayoutResolver`; `OrientationDecider` (vetos, histéresis, NaN); `VirtualListMath` (incluido 200 M filas); `KineticScroller`; scroll a 0 B; `GestureMath`; `SessionStore`; agrupaciones con 20 000 pistas |
| Security (fuzzing) | 31 | §5 |

Ejecutar:

```bash
dotnet test tests/MonshouNoMusic.Tests -c Release
dotnet test tests/MonshouNoMusic.Tests --filter "FullyQualifiedName~Security"   # solo fuzzing
```

Las pruebas con tiempos tienen margen para ejecutarse en paralelo con otras:

- 50 000 pistas: el mejor de 3 intentos debe quedar por debajo de 200 ms;
- el controlador de reproducción espera eventos asíncronos hasta 10 s.

Los tiempos representativos son los del benchmark dedicado (§7).

Las pruebas Zero-GC usan `GC.GetAllocatedBytesForCurrentThread()`, que tiene precisión de byte en
el hilo actual. Antes de medir se calienta el código (JIT por niveles y PGO). Después se miden dos
rondas y se toma la menor: una asignación real por operación aparece en ambas, mientras que una
asignación perezosa única del runtime solo aparece en una. Esto se explica en §7.2.

---

## 4. Fallos reales encontrados y corregidos

| # | Fallo | Impacto | Corrección | Prueba |
|---|---|---|---|---|
| 1 | `PathUtils.IsUnderRoot("/m/a", "/m/a/../../etc")` devolvía `true` | Validación de rutas burlable con `..` | Normaliza con `Path.GetFullPath` si hay segmentos `.`/`..`; nuevo `HasDotSegment` | `PathUtils_IsUnderRoot` (casos `..`) |
| 2 | `FileLogSink` medía el tamaño sin los bytes aún en el búfer | Los logs crecían por encima del límite antes de rotar | Contador `_bytesWritten` (UTF-8 exacto, sin asignaciones) | `FileSink_RotatesAndFormats` |
| 3 | `FlacDecoder.Read` tras un `Open` fallido | `DivideByZeroException` (0 canales) | Guarda de estado: devuelve -1 / `InvalidState` | `Garbage_FailsInOpen` |
| 4 | `FlacDecoder.Open` fallido no liberaba el stream | Descriptor de fichero filtrado por cada fichero dañado | `ReleaseStreamAfterFailedOpen()` en ambos caminos de error | ídem + fuzzing |
| 5 | Renombrar `a.wav` → `A.wav` en Linux con un `A.wav` distinto ya presente | El servicio lo trataba como «solo mayúsculas». La pasarela de escritorio movía el original a `*.mp-rename` y al fallar **lo dejaba con ese nombre**: la pista desaparecía | El servicio detecta la entrada exacta en el directorio y devuelve `DestinationExists`. La pasarela deshace el paso intermedio si falla | `Rename_CaseOnlyOntoDistinctFile…` |
| 6 | `settings.json` con UTF-8 inválido dentro de una cadena | `InvalidOperationException` no capturada: **la app no arrancaba** | Se trata como fichero corrupto: se aparta a `.corrupt` y se usan valores por defecto | `InvalidUtf8_IsQuarantined…` + fuzzing |

Endurecimiento adicional: `DesktopFileGateway.RenameAsync` rechaza cualquier nombre que no sea un
nombre de fichero simple (`..`, separadores, rutas absolutas). Es una segunda barrera además del
saneado del servicio.

### 4.1 Corrección 1.0.1: la interfaz no respondía al abrir la app

**Síntoma (informado al probar la 1.0.0):** la app compilaba y se veía, pero los botones no hacían
nada. Cambiar el tema no cambiaba la interfaz, «Añadir carpeta» no añadía nada y la biblioteca
mostraba «Biblioteca no disponible».

**Causa:** `MainShell` resolvía los servicios en `_EnterTree`. Cuando `Main.tscn` es la escena
principal, Godot mete en el árbol el autoload `AppBootstrap` y la escena en la misma pasada: primero
todos los `_EnterTree` y después los `_Ready`. Ajustes, biblioteca, motor, playlists y demás se
registran en el `_Ready` del autoload, así que el shell los buscaba antes de que existieran. El
`UiContext` quedaba con todo a `null` y cada botón terminaba en un `?.` que no hacía nada, sin error
en el log.

**Por qué no lo detectaron las pruebas:** `UiSmokeTest` crea el shell por código cuando el autoload
ya está listo, así que el orden era distinto al de la app real. Además cambiaba el tema llamando a la
API del servicio, no pulsando el botón.

**Corrección:** el contexto se construye al principio de `MainShell._Ready`. El `_Ready` del autoload
(hermano anterior en la raíz) se ejecuta siempre antes.

**Prueba nueva, `scenes/Diagnostics/UiClickTest.tscn`:** contiene `Main.tscn` instanciada dentro del
propio `.tscn`, así que arranca en el mismo orden que la app. Todas las acciones se hacen con eventos
de ratón reales sobre los botones:

- biblioteca con canciones y reproducir una con un clic;
- tema Claro y AMOLED (se comprueba el ajuste guardado y el color de fondo);
- color de acento, modo coche y salir con Escape;
- añadir carpeta (se acepta el selector emitiendo `dir_selected`);
- interruptor del ecualizador, crear playlist y Play/Pausa.

Resultado en la 1.0.1: **35/35** (la 1.0.1 se anunció como 36/36 por un error al contar las líneas del log; eran 35), y **8 fallos** con el código 1.0.0. Se ejecuta en CI después de `UiSmokeTest`.
También se comprobó a mano la build de release de Linux con Xvfb y clics de `xdotool`: biblioteca,
reproducción, tema Claro, añadir carpeta y nueva playlist.

Otros cambios menores de la 1.0.1:

- El botón «Completo» de Ajustes pasa a llamarse «Reescaneo completo».
- En Windows, la detección del tipo de volumen al añadir una carpeta ignora mayúsculas en la letra
  de unidad.
- `version/code` de Android sube a 2.

### 4.2 Corrección 1.0.2: Android (móvil y tablet)

Informado al probar la 1.0.1 en Android: la rotación no seguía al sensor, en apaisado no se llegaba a
Ajustes, la interfaz táctil costaba de usar y la música no se añadía (memoria interna y SD) aunque se
concedieran los permisos.

| Problema | Causa | Corrección |
|---|---|---|
| La rotación automática no funcionaba | Godot 4.8 trae los sensores **desactivados** por defecto (`input_devices/sensors/enable_gravity=false`), así que `Input.GetGravity()` devolvía 0. Además, `OrientationDecider` daba prioridad a `DisplayServer.OrientationChanged`. En Android ese evento sale de `onConfigurationChanged` y refleja la orientación **de la pantalla**, no la física: con la orientación fijada por la app nunca cambia y anulaba a la gravedad | Se activa `enable_gravity` en `project.godot`. La gravedad (ya rotada por Godot a coordenadas de pantalla) es la señal principal; el evento del sistema solo se usa si no hay gravedad. Nueva prueba en `UiLogicTests` |
| En apaisado no se podía entrar en Ajustes | El riel lateral tenía 7 entradas de 56 dp (≈ 416 dp) y un teléfono apaisado tiene ≈ 360 dp de alto: «Ajustes» quedaba fuera de la pantalla | El riel y la barra lateral están dentro de un scroll; entradas de 52 dp. En teléfono apaisado se oculta el título de la página (salvo para volver atrás) para ganar alto |
| Costaba desplazar las páginas con el dedo | En Godot el arrastre táctil lo procesa el `ScrollContainer`, pero los botones, paneles e interruptores (`MouseFilter.Stop`) no dejan pasar el evento: solo se podía desplazar tocando huecos vacíos | Nuevo `TouchScrollContainer` (Ajustes, Ecualizador, editor, letras, playlists, chips, navegación): pasa a `MouseFilter.Pass` los controles que solo se pulsan. Al superar la zona muerta los botones reciben `NOTIFICATION_SCROLL_BEGIN` y cancelan la pulsación. `ToggleSwitch` ahora solo conmuta si la pulsación empezó y terminó en él y no hubo desplazamiento |
| La música no se añadía | 1) Los escaneos no se encolaban: si se añadía una carpeta mientras corría otro escaneo (p. ej. el primero tras conceder el permiso), el segundo devolvía «scan already running» y la carpeta nunca se escaneaba, sin avisar. 2) El primer escaneo solo vigilaba `/Music` de cada volumen (o la raíz si no existía): la música de Download, de carpetas propias o de la SD no aparecía. 3) En Android 10 faltaba `requestLegacyExternalStorage`, necesario para leer por ruta | 1) `LibraryScanner` encola los escaneos con un `SemaphoreSlim` (prueba `Scanner_ConcurrentScansAreQueuedNotDropped`). 2) `AndroidStorageVolumeProvider.DiscoverMusicDirectories` consulta MediaStore y vigila las carpetas de primer nivel donde hay audio, en todos los volúmenes (`MusicDirectoryDiscovery`, con pruebas). Nuevo botón **«Buscar música»** en Ajustes para bibliotecas ya creadas. Al añadir una carpeta en el móvil se elige antes el volumen (memoria interna, SD, USB), porque el selector integrado no puede subir hasta `/storage`. 3) Los presets Android activan `read_external_storage`: Godot genera `requestLegacyExternalStorage=true` (verificado con `aapt2` en el APK exportado; solo tiene efecto en Android 10) |

**Vista previa móvil en escritorio** (solo para revisar la UI): `godot --path . -- --mobile-preview=2.75`
activa los layouts táctiles con la densidad indicada.

`UiClickTest` añade 5 comprobaciones:

- arrastrar con eventos táctiles (`InputEventScreenTouch`/`ScreenDrag` por `Input.ParseInputEvent`, como
  en Android) empezando sobre un chip: la página se desplaza y el chip no se activa;
- en apaisado con 340 px de alto, el riel deja llegar a Ajustes.

Si se quitan los dos arreglos, fallan 2 comprobaciones.

**Sin verificar en un dispositivo real.** Este entorno no tiene KVM, así que no se puede ejecutar el
emulador de Android. La lectura por ruta con `READ_MEDIA_AUDIO` y la consulta a MediaStore siguen la
documentación de Android, pero no se han probado en un teléfono.

**Formatos:** solo se reconocen MP3, OGG Vorbis, WAV y FLAC. Los `.m4a`/AAC, `.opus` y `.wma` se ignoran
al escanear.

### 4.3 Corrección 1.0.3: vertical y escaneo en Android

Informado al probar la 1.0.2 en móviles: la vista vertical necesitaba adaptarse, «Buscar música» se
quedaba en «Buscando carpetas con música…» y Reescanear no respondía.

- **«Buscar música» ya no puede quedarse colgado:**
  - Tiene un límite de 30 s y captura cualquier error, que se muestra en la línea de estado. Antes una
    excepción en la tarea en segundo plano se perdía y el texto se quedaba fijo.
  - Muestra cada paso: carpetas encontradas, añadidas, o por qué no hay ninguna.
- **Llamadas al plugin desde el hilo principal:** `AndroidPluginBridge` envía `getStorageVolumes` y
  `queryMediaStoreAudio` al hilo principal de Godot cuando se piden desde el escáner o el arranque. Es el
  camino que usa el propio motor. Si en 10 s no se atiende, se llama directamente.
- **Errores visibles:** el arranque y el primer escaneo tras conceder el permiso registran cualquier
  excepción. Antes se perdían sin rastro.
- **Reescanear** ya no se rechaza si hay otro escaneo: se pone en cola y lo indica. Nuevo botón **«Detener
  escaneo»**. Al abrir Ajustes se muestra el progreso del escaneo en curso.
- **«Copiar diagnóstico»** copia al portapapeles un informe para pegarlo en un mensaje: versión, Android/API
  y modelo, estado del permiso, volúmenes legibles, carpetas, número de canciones, estado del escaneo y las
  últimas 80 líneas del registro.
- **Permisos:** en Android 13+ basta el permiso **«Música y audio»** (`READ_MEDIA_AUDIO`). En 12 y
  anteriores es «Almacenamiento» (`READ_EXTERNAL_STORAGE`). No hace falta «Todos los archivos».
- **Vertical:**
  - Los chips de tema y orientación y los colores de acento saltan de línea (`HFlowContainer`) en vez de
    cortarse.
  - En pantallas de 480 dp o más de ancho (móviles grandes y tablets en vertical), la barra inferior
    muestra las 7 secciones. En las estrechas muestra 4; Letra, Visualizador y Ecualizador siguen en el
    reproductor.
- APK de comprobación exportado: `versionCode 4`, `versionName 1.0.3`.
- Pruebas: 220/220, `UiClickTest` 40/40, `UiSmokeTest` OK.
- **Sigue sin verificarse en un dispositivo real.**

### 4.4 Corrección 1.0.4: SQLite no abría en Android y la UI se cortaba en vertical

Informado al probar el APK 1.0.3: «No se pudo buscar música: SqliteLibraryRepository.Initialize» y la
interfaz cortada en vertical.

- **Causa raíz (comprobada en el APK):**
  - `SQLitePCLRaw.lib.e_sqlite3` no trae un binario `android-*` para .NET. Al publicar para
    `android-arm64`/`android-x64`, el SDK cae al activo nativo `linux-arm64`/`linux-x64`.
  - Godot copia la salida de publish al APK, de modo que `lib/arm64-v8a/libe_sqlite3.so` era la build
    **glibc de Linux** (`readelf -d` → `NEEDED libc.so.6`, md5 idéntico al de `runtimes/linux-arm64`).
  - Esa biblioteca pisaba la build de Android del plugin AAR. En Android no existe `libc.so.6`, así que
    SQLite nunca cargaba: sin base de datos no hay biblioteca, ni escaneo, ni «Buscar música».
- **Arreglo:** dos targets en `MonshouNoMusic.csproj` (`MnmDropLinuxSqliteOnAndroid*`) retiran
  `libe_sqlite3.so` de copy-local y de publish cuando el RID empieza por `android`. Queda la del AAR,
  compilada con el NDK. Verificado en el APK exportado: `arm64-v8a` y `x86_64` dependen de `libc.so`,
  `libm.so`, `libdl.so` y `liblog.so` (Bionic) y su md5 coincide con `jni/<abi>/libe_sqlite3.so` del AAR.
- **Carga más robusta:**
  - El plugin Kotlin precarga `e_sqlite3` con `System.loadLibrary` y guarda el error si falla.
  - `AndroidSqliteBootstrap` prueba el nombre corto, la ruta dentro del APK (`<apk>!/lib/<abi>/`) y
    `nativeLibraryDir`, y registra el error de cada intento.
- **Errores visibles:** si la base de datos no abre, el aviso y la línea de estado de Ajustes muestran el
  tipo y mensaje de la excepción raíz. «Copiar diagnóstico» incluye ese error y el informe de carga de
  SQLite. Buscar, Reescanear y Añadir carpeta lo indican en vez de fallar sin explicación.
- **Vertical:**
  - El estado del escaneo, el estado de la biblioteca y la información de carátula ajustan el texto en
    varias líneas. Antes un mensaje largo (como el error de SQLite) ensanchaba Ajustes por encima de la
    pantalla.
  - Los avisos se recolocan al cambiar el tamaño o girar la pantalla; antes podían quedar fuera.
  - Los chips del visualizador (estilo y FPS) bajan de línea.
  - `UiClickTest` comprueba ahora a 360 dp en vertical que ninguna sección se sale por la derecha, con un
    aviso largo en pantalla. Sin estos arreglos fallan 7 comprobaciones.
- APK de comprobación exportado: `versionCode 5`, `versionName 1.0.4`.
- Pruebas: 220/220, `UiClickTest` 47/47, `UiSmokeTest` OK.
- **Sigue sin verificarse en un dispositivo real.**

### 4.5 Pulido 1.0.5: segundo plano, notificación, álbumes, transiciones, modo coche e icono

Informado al probar la 1.0.4 (la biblioteca ya funcionaba): la pista avanzaba sin sonido en segundo
plano, adelantar desde la notificación fuera de la app no funcionaba, los álbumes no mostraban sus
canciones, la Biblioteca se cortaba en vertical; además se pidió nuevo icono, transiciones más fluidas y
mejorar el modo coche.

- **Audio en segundo plano:**
  - Godot pausa su salida OpenSL en `onPause` (`GodotLib.focusout`). El plugin la reactiva con
    `GodotLib.focusin()` si `keepAudioAlive` está activo.
  - El fallo: el puente C# solo activaba `keepAudioAlive` al arrancar el servicio y lo desactivaba en
    cualquier `Stopped`. Tras una parada intermedia ya no se volvía a activar, así que la app quedaba en
    silencio al salir de ella.
  - Ahora `AndroidMediaSessionBridge` lo deriva de cada cambio de estado (activo en Playing, Buffering y
    Loading). Si cambia con la app ya en segundo plano (botones de la notificación, auriculares), el
    plugin reanuda o vuelve a pausar el driver en ese momento. La cola del hilo de render de Godot se
    atiende aunque su bucle esté pausado.
- **Notificación y pantalla de bloqueo:** un salto (`seekTo` desde la notificación, Bluetooth o la app) no
  cambia el estado, así que nadie publicaba la nueva posición y la barra del sistema volvía al punto
  anterior. `PlaybackController.Seek` la publica en el acto.
- **Álbumes:**
  - Nueva prueba xUnit: cada álbum, artista y género, con etiquetas mezcladas (mayúsculas, artista del
    álbum distinto, comillas, espacios), abre exactamente sus pistas.
  - `UiClickTest` abre un álbum con clic en escritorio y con el dedo a 360 dp, y comprueba que se ven
    sus canciones.
  - Red de seguridad: si el filtro de artista no casara con ninguna pista, se muestra el álbum sin filtrar.
  - En el teléfono no se ha podido reproducir el fallo. Si persiste, «Copiar diagnóstico» lo registra.
- **Biblioteca y páginas en vertical:**
  - Las pestañas (Canciones, Álbumes…) saltan de línea en vez de quedar cortadas por el borde.
  - La cabecera de álbum o playlist ya no ensancha la página: los botones saltan de línea. Lo comprueba
    `UiClickTest` a 360 dp.
  - `SafeAreaContainer` vuelve a leer el área segura cada 0,5 s: Android entrega los márgenes de las
    barras del sistema después del primer frame y los cambia sin que cambie el tamaño de la ventana.
- **Transiciones:**
  - Saltar de canción a mano (siguiente, anterior o tocar otra) funde la pista que sonaba en 0,35 s
    mientras se carga la nueva, en vez de cortarla en seco con un clic y un silencio.
  - La nueva entra con un fundido de 80 ms. Gapless y crossfade automáticos no cambian.
  - `AudioSmokeTest` prueba un salto y dos saltos encadenados en pleno fundido.
- **Modo coche:**
  - Tiempos transcurrido y total grandes, línea «A continuación», reloj y botones de aleatorio y repetir
    de 64 dp.
  - La pantalla no se apaga mientras está visible; se restaura al salir.
  - En vertical, la carátula pasa arriba y los controles debajo.
- **Icono:**
  - La corchea enviada por el usuario, vectorizada con potrace, en blanco sobre degradado violeta:
    `icon.svg`, iconos adaptativos de Android (fondo, primer plano y monocromo, en `assets/icons/`),
    icono de la notificación y marcador de carátula dentro de la app.
  - La silueta interna es un array estático: la propiedad `ReadOnlySpan<float> => [...]` asignaba en cada
    dibujo y la prueba Zero-GC lo detectó.
- APK de comprobación exportado: `versionCode 6`, `versionName 1.0.5`.
- Pruebas: 221/221, `UiClickTest` 55/55, `UiSmokeTest` OK (Zero-GC 0 B), `AudioSmokeTest` OK.
- **Sigue sin verificarse en un dispositivo real.**

### 4.6 Corrección 1.0.6: páginas sin altura, toques, acento, tema Estelar, modo coche y playlists inteligentes

Informado al probar la 1.0.5 en un Galaxy S25 Ultra.

- **Páginas con altura 0 (causa del editor de playlist inteligente vacío; probable en los álbumes):**
  - Las páginas anclaban su contenido con `SetAnchorsPreset(FullRect)` antes de tener tamaño. Ese método
    solo cambia los anclajes y conserva los márgenes calculados en ese momento. Según el orden de
    maquetación, el contenido podía quedar con altura 0.
  - Medido en el editor de playlists inteligentes: `ScrollContainer` de 490×0. Por eso «Inteligente» no
    mostraba nada.
  - Las 37 llamadas pasan a `SetAnchorsAndOffsetsPreset(FullRect)`, que fija márgenes 0.
  - `UiClickTest` comprueba que cada sección ocupa toda la altura y que la lista de un álbum ocupa la
    página.
  - La página de álbum muestra un aviso si no encuentra canciones. El registro (incluido en «Copiar
    diagnóstico») anota cada apertura: álbum, artista, pistas esperadas y encontradas.
- **Toques en pantalla táctil:**
  - Las listas no dejan una fila resaltada al tocarla con el dedo; la selección queda para teclado y
    ratón. Se detecta con `InputEvent.DeviceIdEmulation`.
  - `TouchHoverReset` borra el resaltado (hover) del último botón al levantar el dedo. Godot dejaba el
    puntero emulado encima del botón.
  - Tocar mientras una lista o página se desliza por inercia solo la detiene, como en Android, en
    `VirtualList` y `TouchScrollContainer`. En el motor no se ha podido reproducir el clic fantasma que
    abría el selector de archivos.
  - Nuevas comprobaciones: sin selección tras tocar, sin hover al soltar y sin activar el botón bajo el
    dedo al frenar una inercia.
- **Acento:**
  - «Acento desde la carátula» pasa a estar desactivado por defecto, con nueva clave
    `accentFromArtworkOptIn`. El valor antiguo, que venía activado, se ignora.
  - Elegir un color de acento desactiva la opción.
  - Prueba xUnit nueva.
- **Tema Estelar:**
  - Azul noche (`#05070F`), superficies índigo apagadas y texto color luz de estrella.
  - Detrás del contenido, un campo de 140 estrellas estático y dos nebulosas difusas por debajo del 5 % de
    opacidad.
  - Solo se redibuja al cambiar de tamaño; Zero-GC sigue en 0 B. Captura actual en
    [`docs/capturas/escritorio_tema_estelar.png`](capturas/escritorio_tema_estelar.png).
- **Modo coche:**
  - Los botones y la barra se escalan por escalones según la altura útil.
  - En un móvil apaisado (unos 411 dp, menos con la barra de navegación) el botón de pausa quedaba
    cortado.
  - `UiClickTest` comprueba que el botón se ve entero a 891×411, 891×370, 780×340 y 411×891. A 780×340
    fallaba sin el arreglo.
- **Playlists inteligentes:**
  - El editor explica qué son y ofrece plantillas: «Añadidas recientemente», «Más escuchadas»,
    «Escuchadas esta semana», «Nunca escuchadas» y «Alta calidad (FLAC)».
  - Por defecto aplica la primera plantilla. La regla anterior, «más de 5 reproducciones», salía vacía en
    una biblioteca nueva.
  - Al guardar, la playlist se abre para ver sus canciones.
  - Corregida una tarjeta de regla que se añadía a dos padres y no aparecía.
- Los avisos en pantalla también quedan en el registro, para el diagnóstico.
- APK de comprobación exportado: `versionCode 7`, `versionName 1.0.6`.
- Pruebas: 222/222, `UiClickTest` 75/75, `UiSmokeTest` OK (Zero-GC 0 B), `AudioSmokeTest` OK.
- **Sigue sin verificarse en un dispositivo real.**

### 4.7 Corrección 1.0.7: cierre al saltar pistas, notificación desincronizada y biblioteca vacía cortada

Informado al probar la 1.0.6 en un Galaxy S25 Ultra: la app se cerraba al pulsar «Siguiente» varias veces,
la reproducción y la notificación se desincronizaban en segundo plano al bloquear y desbloquear, y el aviso
de biblioteca vacía (texto y botón «Ir a Ajustes») se salía por la derecha (captura del usuario).

- **Biblioteca vacía cortada:**
  - El aviso se anclaba con `SetAnchorsPreset(Center)`: su esquina superior izquierda quedaba en el centro y
    crecía solo hacia la derecha. Ahora ocupa toda la zona (`SetAnchorsAndOffsetsPreset(FullRect)`), el texto
    ajusta con márgenes de 24 dp y el botón queda centrado.
  - El mismo patrón se corrigió en el aviso de Playlists vacías y en el estado de Letras.
  - `UiClickTest` muestra el aviso a 360×780 y a 891×411 (apaisado con barra lateral) y comprueba que cabe y
    que «Ir a Ajustes» está centrado. Con el código 1.0.6 falla en 3 comprobaciones; el botón medía
    x=180–460 en una pantalla de 360, igual que en la captura.
- **Cierre al pulsar «Siguiente» muchas veces** (sin poder ver el registro del teléfono; se corrigieron las
  causas posibles encontradas en el código):
  - Cada pulsación lanzaba su propia carga de pista. Un MP3 se lee entero en memoria (alquiler del
    `ArrayPool` redondeado a potencia de 2, más la copia de Godot), así que una ráfaga sumaba cientos de MB
    a la vez. Ahora hay como mucho una carga en curso; las pulsaciones intermedias solo actualizan cuál es la
    última, que se carga al terminar la actual.
  - `DecodeWorker` decodificaba una fuente FLAC fuera del cerrojo. Al saltar, el hilo de audio la liberaba a
    mitad de un `Read`: el búfer del decodificador volvía al `ArrayPool` mientras se seguía escribiendo en
    él. `Remove` espera ahora a que termine el bloque en curso. Nueva prueba xUnit
    `DecodeWorker_RemoveWaitsForTheBlockBeingDecoded`, que falla con el código 1.0.6.
  - Una excepción no prevista al cargar una pista en un hilo del pool cerraba el proceso. Se captura y la
    pista cuenta como fallida.
  - Las llamadas al plugin desde hilos del pool (carátula de la notificación, escáner) pasan por un hilo JNI
    dedicado (`AndroidJniThread`). Godot adjunta a la JVM cada hilo que llama al plugin y no lo desadjunta
    nunca, y los hilos del pool terminan al quedar ociosos.
  - Servicio Android: la publicación de la notificación nunca lanza (sesión ya liberada, límites del
    sistema) y las carátulas se reducen a 512 px como mucho. Antes una de 1000 px viajaba entera (4 MB).
  - `AudioSmokeTest` hace una ráfaga de 40 saltos (varios en el mismo frame) y `UiClickTest` 30 toques
    seguidos en el botón «Siguiente» del minirreproductor. En ambos la pista que suena coincide con la de la
    cola al terminar.
- **Desincronización en segundo plano y en la notificación:**
  - La posición de MP3/OGG/WAV se calculaba con el reloj de pared. Android detiene el driver de audio de
    Godot al bloquear la pantalla o salir de la app hasta que el plugin lo reactiva; en ese hueco la
    posición seguía avanzando sin sonido y la pista se cambiaba antes de terminar. El motor lleva ahora un
    reloj de audio que no avanza mientras el driver no mezcla (`AudioServer.GetTimeSinceLastMix`, consultado
    10 veces por segundo porque toma el cerrojo del driver).
  - Las actualizaciones de la notificación llegaban a la vez desde el hilo de audio, el pool y el hilo
    principal, sin orden: una carátula o un estado viejos podían pisar a los nuevos. `AndroidMediaSessionBridge`
    guarda el último valor y lo envía desde un único hilo. Además compara cada 2 s la posición que
    muestra el sistema con la del motor y la corrige si se desvía más de 0,75 s. También reenvía todo al
    volver a la app.
  - Android descarta las actualizaciones de notificación de una app que pasan de unas 5 por segundo. Al
    saltar varias pistas seguidas se podía perder la última y la notificación quedaba con otra canción. El
    servicio publica ahora como mucho una cada 300 ms y siempre la última.
  - Al empezar a cargar otra pista se publicaba la posición de la anterior; ahora se publica 0.
- Firma: el APK se firma con un keystore de depuración nuevo, guardado en la carpeta del proyecto
  (`build-keys/`) para las siguientes versiones. El de la 1.0.6 se creó en un entorno temporal y no se
  conserva, así que **hay que desinstalar la 1.0.6 antes de instalar la 1.0.7** (la biblioteca se vuelve a
  escanear).
- APK de comprobación exportado: `versionCode 8`, `versionName 1.0.7`.
- Pruebas: 223/223, `UiClickTest` 80/80, `UiSmokeTest` OK (Zero-GC 0 B), `AudioSmokeTest` OK, benchmarks
  `OK: 0 violaciones Zero-GC`.
- **Sigue sin verificarse en un dispositivo real.**

---

### 4.8 Revisión 1.0.8: fallos silenciosos, consumo en reposo, carátulas y pulido visual

Revisión completa del código (audio, almacenamiento, metadatos, plataforma e interfaz) buscando fallos que
no dan error visible, cierres y cuellos de botella. Nada de lo que sigue cambia el formato de la base de
datos ni de los ajustes: la 1.0.8 se instala encima de la 1.0.7.

**Reproducción y cola**

| Fallo | Causa | Arreglo |
|---|---|---|
| Sonaba una canción y la interfaz señalaba otra | La siguiente pista se enlaza al motor hasta 30 s antes de acabar la actual. Si en ese intervalo se cambiaba la cola (aleatorio, repetición, mover, quitar, «reproducir a continuación»), el motor seguía con la pista antigua y la cola avanzaba a otra | `PlaybackController.Queue` es ahora una vista que avisa de cada cambio; si la siguiente ya no coincide con la enlazada, se vuelve a preparar. Al empezar una pista enlazada, la cola se coloca sobre la que suena de verdad (`IPlaybackQueue.JumpToTrack`) |
| La reproducción se paraba sola al acabar una canción | Si la siguiente pista no terminaba de cargar a tiempo (SD lenta, salto cerca del final) o su fichero fallaba, el motor avisaba de «cola terminada» aunque quedaran canciones | `OnQueueEnded` comprueba la cola: si queda siguiente, continúa con ella |
| Reproducir no hacía nada | La pista actual de la cola (o de la sesión guardada) ya no estaba en la biblioteca | Se salta a la siguiente |
| Al quitar de la cola la pista que sonaba, luego se saltaba una canción | La cola pasaba a apuntar a la siguiente mientras seguía sonando la quitada | Se pasa a la siguiente en el momento (o se para si la cola queda vacía) |
| Un favorito recién marcado se desmarcaba solo; el contador de reproducciones retrocedía | Las estadísticas se guardaban enteras a partir de una copia antigua de la pista (la del motor o la de la lista) | `RecordPlayAsync` (suma 1 en SQL) y `SetFavoriteAsync` (solo ese campo). El favorito se conmuta leyendo antes el estado real |

**Consumo y rendimiento**

- El hilo de audio despertaba 100 veces por segundo aunque no sonara nada, y el de decodificación 66. En
  pausa o parado ahora duermen (250 ms y 1 s) y cualquier orden los despierta al instante.
- Carátulas: la cola de carga era FIFO y sin límite. Tras un desplazamiento largo por una biblioteca grande,
  las carátulas visibles esperaban detrás de miles de filas que ya no estaban en pantalla. Ahora es una pila
  acotada (160): se atiende primero lo último pedido y se descarta lo más antiguo.
- La caché de miniaturas en disco no tenía tope (una miniatura por pista y tamaño: cientos de MB con
  bibliotecas grandes). Al arrancar se recorta al cuádruple del presupuesto de memoria (192 MB en móvil,
  512 MB en escritorio) borrando las más antiguas.
- Inercia de las listas: la velocidad al soltar se medía con el tiempo acumulado por frame, así que todos
  los eventos táctiles de un mismo frame (pantallas de 120 Hz) compartían marca de tiempo y la inercia salía
  irregular. Se usa el reloj real. Las listas ocultas ya no hacen layout ni binding.

**Cierres y bloqueos**

- Al salir, si el hilo de audio o el de decodificación no terminaban en 1 s (lectura colgada), se liberaba
  su evento de espera y el hilo lanzaba `ObjectDisposedException` fuera de todo `try`: el proceso acababa con
  error. Ya no se libera en ese caso. Lo mismo con el semáforo de escritura de SQLite.
- Escáner: un fichero que hiciera lanzar una excepción no prevista al lector de metadatos mataba a ese
  lector; con todos caídos, el escaneo no terminaba nunca. Ahora cuenta como error del fichero. Cualquier
  otra excepción deja el escaneo en «Failed» en vez de «Escaneando…» para siempre.
- Carátulas: una excepción no prevista terminaba el hilo de carga y dejaban de aparecer hasta reiniciar.
- Listas: una página que fallaba al cargarse quedaba en blanco para siempre; ahora se reintenta.
- Arranque: una excepción no prevista al componer los servicios dejaba la interfaz esperando sin mensaje.
- Sesión: salir (o pasar a segundo plano) antes de que terminara el arranque guardaba una cola vacía encima
  de la sesión anterior.

**Android**

- Atrás con música sonando deja la app en segundo plano (método nuevo `moveTaskToBack` del plugin) en vez
  de pedir confirmación para cerrar y cortar la música. Sin música, sigue la doble pulsación para salir.
- La sesión se guarda en cada cambio de pista también con la app en segundo plano (antes solo con el bucle
  principal activo): si el sistema cerraba la app, al volver aparecía la canción de horas antes.
- Con la app cerrada, pulsar un botón de los auriculares arrancaba el servicio sin motor y dejaba una
  notificación vacía fija. El servicio se detiene si no hay app.
- La carátula de la notificación ya no parpadea al cambiar de pista dentro del mismo álbum.

**Interfaz (móvil y escritorio)**

- Carátulas con esquinas redondeadas y borde suavizado en toda la app (shader
  `assets/shaders/rounded_rect.gdshader`); antes solo el marcador era redondo.
- Reproductor: resplandor de fondo con el color de acento (sigue a la carátula si la opción está activa).
- Escritorio: la fila bajo el ratón se resalta. Selección, pista en curso y navegación usan píldoras
  redondeadas (`RoundedPainter`, sin asignaciones).
- Las carátulas que tardan en decodificarse (SD lenta) ya no se quedan con el marcador: la vista espera
  15 s en vez de 4.

**Verificación**

- 230/230 pruebas (7 nuevas: re-enlace de la siguiente pista, cola que sigue a lo que suena, continuar tras
  «cola terminada», pista ausente, favorito frente a contador, aviso en segundo plano, `JumpToTrack`).
- `UiSmokeTest` ALL PASS (Zero-GC 0 B), `UiClickTest` ALL PASS, `AudioSmokeTest` OK, `MetadataSmokeTest` OK,
  benchmarks `OK: 0 violaciones Zero-GC`. Compilación `Debug` y `ExportRelease` con 0 avisos.
- APK exportado: `versionCode 9`, `versionName 1.0.8`, firmado con `build-keys/debug.keystore` (el mismo de
  la 1.0.7).
- **Sigue sin verificarse en un dispositivo real.** Los cambios de Android (Atrás, guardado en segundo
  plano, servicio sin app, carátula de la notificación) están comprobados por compilación y lectura, no en
  un teléfono.

---

### 4.9 Corrección 1.0.9: editor de playlist inteligente y diálogo de importar .m3u8 cortados en vertical

En un teléfono en vertical, dos pantallas se veían «partidas»: solo aparecía la mitad izquierda y el resto
quedaba fuera de la pantalla. Se reprodujeron en escritorio con la ventana a 360×780 y 412×892 y el diálogo
integrado forzado (`FilePicker.ForceBuiltIn`), que es el que usa Android.

| Pantalla | Causa | Arreglo |
|---|---|---|
| Editor de playlist inteligente (`SmartPlaylistEditorView`) | Cada `OptionButton` medía lo que su opción más larga («Última reproducción», «en los últimos (días)»). Dos en una fila, más la fila «Ordenar por» con texto y dos desplegables, pedían más de 500 dp de ancho; el `ScrollContainer` dejaba crecer el contenido hacia la derecha y todo (párrafo, nombre, tarjetas de regla, botones) se salía de la pantalla | Los desplegables ya no se ajustan a la opción más larga (`FitToLongestItem = false`, recorte con puntos suspensivos) y reparten el ancho. Campo/operador y orden/dirección van en un `HFlowContainer`: en una fila si caben, uno debajo del otro en vertical. «Ordenar por» pasa a ser una etiqueta encima. El scroll horizontal queda desactivado, así que el contenido siempre se ajusta al ancho |
| Importar .m3u8 y elegir carpeta (`FilePicker`, `FileDialog` integrado) | El diálogo completo de Godot 4.8 (favoritos, recientes, selector de vista, orden, filtro) necesita más de 600 dp de ancho; en una ventana de 344 dp quedaba cortado por la derecha y el título flotaba sin fondo sobre la página de detrás | En móvil se desactivan favoritos, recientes, cambio de vista, orden, ocultos y filtro, y se usa la vista de lista: el diálogo pasa a necesitar 318 dp. El marco se extiende por detrás del título. Los rótulos internos, que salían en inglés porque las plantillas de exportación no traen las traducciones del editor, se registran en español |

El mismo `FilePicker` abre el selector de carpetas de Ajustes, «Mover a…» y «Elegir imagen», que quedan
arreglados a la vez. En escritorio no cambia nada: se sigue usando el diálogo nativo del sistema.

Comprobaciones nuevas en `UiClickTest` (ventana vertical de 360 dp): el editor de playlist inteligente cabe a
lo ancho (contenido mínimo 266 de 360) y el diálogo de importar cabe a lo ancho (necesita 318, mide 344).

- APK exportado: `versionCode 10`, `versionName 1.0.9`, firmado con `build-keys/debug.keystore` (el mismo de
  las versiones anteriores): se instala encima de la 1.0.8 sin perder la biblioteca ni los ajustes.
- No se ha probado en un teléfono físico ni en emulador: la verificación es la de escritorio descrita arriba.

### 4.10 Versión 1.1.0: temporizador, carpetas, Android Auto, estadísticas y velocidad

Cinco funciones nuevas. La base de datos pasa al esquema v2 (solo añade dos tablas): una biblioteca de la
1.0.x se actualiza sola al abrirla, sin perder nada.

| Función | Qué hace | Dónde está |
|---|---|---|
| **Temporizador de apagado** | Pausa la música a los 5, 15, 30, 45, 60, 90 o 120 minutos, bajando el volumen los últimos 6 s, o deja terminar la canción que suena y no empieza la siguiente. El botón del reproductor muestra la cuenta atrás | `PlaybackController` (`StartSleepTimer`, `SleepAtEndOfTrack`, `CancelSleepTimer`), `PlaybackExtras`, botón en `NowPlayingView` y en Ajustes |
| **Navegar por carpetas** | Pestaña «Carpetas» en la Biblioteca: cada carpeta del almacenamiento que contiene canciones, con su ruta y su número de canciones. Al entrar se ven las canciones ordenadas por nombre de archivo. Funciona con la búsqueda | `LibraryGroupKind.Folder`, `TrackQuery.DirectoryFilter`, `LibrarySchema.DirectoryExpr`, `LibraryView` |
| **Android Auto** | La app aparece en la pantalla del coche con siete secciones: todo en aleatorio, cola actual, playlists, álbumes, artistas, favoritas y añadidas recientemente. Al elegir una canción se reproduce su lista completa desde ahí. Admite órdenes de voz («reproduce …») | Plugin: `PlaybackService` como `MediaBrowserServiceCompat`. App: `MediaBrowseCatalog`, `AndroidAutoBridge` |
| **Estadísticas de escucha** | Reproducciones, tiempo escuchado y canciones distintas, y los 10 primeros en canciones, artistas y álbumes, por periodo: 7 días, 30 días, 12 meses o todo. Tocar una canción la reproduce; tocar un artista o un álbum abre sus canciones | Tabla `play_history`, `ILibraryRepository.GetListeningStatsAsync`, `StatsView` (Ajustes → Reproducción) |
| **Velocidad de reproducción** | 0,5× a 2× en siete pasos, con la opción de mantener el tono. Las pistas de 10 minutos o más (audiolibros, sesiones) recuerdan por dónde iban y se retoman ahí | `AudioSettings.PlaybackSpeed` / `PreservePitch` / `ResumeLongTracks`, `AudioOutputGraph.ApplySpeed`, `AudioEngine`, tabla `track_resume` |

**Decisiones de diseño**

- El temporizador usa `System.Threading.Timer` y no el bucle de Godot, que en Android se detiene con la app
  en segundo plano: es justo cuando se usa (pantalla apagada, de noche).
- «Al terminar esta canción» retira la pista que el motor ya tenía enlazada para el gapless y, al acabar, deja
  la cola apuntando a la siguiente sin reproducirla: al pulsar Reproducir se continúa por donde tocaba.
- La velocidad se aplica con `AudioStreamPlayer.PitchScale` en todos los reproductores (el polifónico de
  MP3/Ogg/WAV y los generadores de FLAC, uno por frecuencia de muestreo). «Mantener el tono» activa un `AudioEffectPitchShift` al final
  del bus con el factor inverso; a velocidad normal el efecto queda desactivado y no consume nada.
- Las estadísticas por periodo necesitan un historial que la 1.0.x no guardaba (solo un contador y la última
  fecha por canción). La migración lo siembra con la última reproducción conocida de cada canción y a partir
  de ahí se registra cada reproducción. «Todo» sigue usando los contadores, así que no pierde lo anterior.
- El tiempo de escucha es aproximado: cada reproducción cuenta la duración completa de la pista.
- La carpeta de una pista se calcula en SQL (`rtrim(ruta, ruta-sin-barras)`), sin columna nueva ni reescaneo.
  Las rutas de Windows se normalizan a «/».
- El catálogo de Android Auto limita cada lista a 500 canciones y 1 000 grupos: una pantalla de coche no está
  pensada para recorrer miles de filas y Android limita el tamaño de cada respuesta.

**Fallos encontrados por las pruebas durante el desarrollo**

| Fallo | Arreglo |
|---|---|
| FLAC a 2× sonaba a saltos y avanzaba a 1,0–1,4×: el generador consumía el doble de frames por segundo y el margen que se le adelantaba (0,1 s de audio) se agotaba entre dos vueltas del hilo de bombeo. Lo detectó `UiClickTest` al medir el avance real | El margen se mide ahora en tiempo real (`ManagedTargetLeadSeconds × velocidad`). Medido después: 0 cortes y 1,83–2,0× |
| El texto del botón de velocidad asignaba 72 bytes por frame (una expresión de colección devuelta como `ReadOnlySpan<float>` creaba un array en cada consulta). Lo detectó la comprobación Zero-GC de `UiSmokeTest` | La tabla de velocidades es un array estático. Medido después: 0 B en 600 frames |

**Verificación**

- 244/244 pruebas xUnit (14 nuevas): temporizador con tiempo y cancelado durante el fundido, fin de canción y
  su cancelación, velocidad comunicada a la sesión multimedia, pistas largas que se retoman y se olvidan al
  terminar, carpetas (rutas de Android, de Windows, con tildes, raíz, mayúsculas, intento de inyección SQL),
  estadísticas por periodo, actualización de una base v1 con siembra del historial, ajustes nuevos con valor
  manipulado, y el catálogo de Android Auto (secciones, álbum, artista, playlist, cola, búsqueda por voz, ids
  manipulados, nombres con caracteres especiales).
- `UiClickTest` (dentro del motor, ventana vertical de 360 dp), con comprobaciones nuevas: La pestaña Carpetas
  y la pantalla de estadísticas caben a lo ancho; el temporizador se activa y se desactiva desde el diálogo y
  pausa la música al cumplirse; la posición avanza a 1,00×, 2,01× y 0,50× en MP3 y a 0,96×, 1,83× y 0,46× en
  FLAC; una pista nativa de 6,0 s a 2× suena en 3,1 s.
- `UiSmokeTest`, `AudioSmokeTest` (13 pistas) y `MetadataSmokeTest`: sin fallos. Benchmarks: 0 violaciones
  Zero-GC.
- `dotnet build` en Debug y ExportRelease con `-warnaserror`: 0 avisos. El plugin compila con Gradle.

**Sin verificar**

- **Android Auto no se ha probado**: ni en un coche ni en el simulador (Desktop Head Unit), que no se puede
  ejecutar en el entorno de compilación. Está comprobado que el plugin compila, que el manifiesto del APK
  declara el servicio y la app de coche, y la lógica del catálogo con pruebas unitarias. La conexión real con
  Android Auto queda para la prueba en dispositivo (ver `MANUAL_TECNICO.md` §11).
- Nada de la 1.1.0 se ha ejecutado en un teléfono físico. En particular, la calidad de «Mantener el tono»
  (el efecto de Godot introduce algo de eco metálico en música; en voz se nota menos) hay que juzgarla de oído.

**Límites conocidos de la 1.1.0**

- Android Auto necesita la app abierta en el teléfono (el audio lo produce Godot). No muestra carátulas en
  las listas del coche; sí la de la canción que suena.
- Un APK instalado a mano solo aparece en Android Auto con «Fuentes desconocidas» activado en sus ajustes de
  desarrollador.
- Una versión anterior de la app no abre una biblioteca ya actualizada a v2: no se puede volver a la 1.0.9
  sin borrar los datos de la app.
- Al enlazar sin pausas con una pista larga, esta empieza desde el principio; la posición guardada solo se
  usa cuando la eliges tú.

- APK exportado: `versionCode 11`, `versionName 1.1.0`, firmado con `build-keys/debug.keystore` (el mismo de
  las versiones anteriores): se instala encima de la 1.0.9 sin perder la biblioteca ni los ajustes.

### 4.11 Corrección 1.1.1: letra ilegible y cuatro fallos menores

Encontrados al hacer las capturas de la 1.1.0 para la documentación. Ninguna prueba los detectaba: `UiClickTest` medía el
ancho de las páginas, pero no el del texto de la letra, ni el modo coche en vertical, ni el panel derecho.

- La letra salía con una letra por renglón, el modo coche se cortaba en vertical, el panel derecho de escritorio se cortaba,
  las carátulas de carpeta no se mostraban y «Acento desde la carátula» tardaba una canción en aplicarse.
- Causas, arreglos y pruebas, uno por uno: [`MANUAL_TECNICO.md` §12](MANUAL_TECNICO.md#12-fallos-de-la-110-corregidos-en-la-111).
- Sin cambios en la base de datos, en los ajustes ni en el plugin Android.
- Pruebas: 245/245 (1 nueva), `UiClickTest` 123/123 (8 nuevas), `UiSmokeTest` 33/33, `AudioSmokeTest` y
  `MetadataSmokeTest` sin fallos, benchmarks `OK: 0 violaciones Zero-GC`. `dotnet build` en Debug y ExportRelease con `-warnaserror`: 0 avisos.
- **Sin verificar en un teléfono.**

### 4.12 Corrección 1.1.2: la música se paraba con salida de audio externa

Aviso desde un Galaxy S25 Ultra: con reproductores externos la música fallaba o se paraba.

- Salida de audio propia que se reconecta sola, primer plano durante la pausa y entre canciones, y foco de audio durante la
  carga. Causas, diseño y límites: [`MANUAL_TECNICO.md` §13](MANUAL_TECNICO.md#13-paradas-con-salida-de-audio-externa-112).
- «Copiar diagnóstico» añade el estado de la salida, y el registro, el origen de cada orden externa.
- Sin cambios en la base de datos ni en los ajustes.
- Pruebas: 246/246 (1 nueva), `UiClickTest` 123/123, `UiSmokeTest` 33/33, `AudioSmokeTest` y `MetadataSmokeTest` sin fallos,
  benchmarks `OK: 0 violaciones Zero-GC`, prueba nativa sin fallos.
- APK exportado: `versionCode 13`, `versionName 1.1.2`, con la misma firma.
- **Causa deducida del código, no reproducida. Sin verificar en un teléfono ni con Bluetooth real.**

### 4.13 Corrección 1.1.3: auditoría de seguridad

- 13 de los 15 hallazgos corregidos. Lista, arreglos y límites: [`MANUAL_TECNICO.md` §14](MANUAL_TECNICO.md#14-auditoría-de-seguridad-113).
- Primer APK entregado sin modo depuración, con la misma firma.
- Sin cambios en la base de datos ni en los ajustes.
- Pruebas: 265/265 (19 nuevas), `UiClickTest` 123/123, `UiSmokeTest` 33/33, `AudioSmokeTest` y `MetadataSmokeTest` sin
  fallos, benchmarks `OK: 0 violaciones Zero-GC`, prueba nativa sin fallos con los sanitizadores.
- APK exportado: `versionCode 14`, `versionName 1.1.3`. En un emulador de Android 14 se instala encima de la 1.1.2 y abre con la misma biblioteca.
- **Sin verificar en un teléfono.**

### 4.14 Versión 1.1.4: núcleo aislado de Godot

- `Core`, `Utils`, `Storage` y `Metadata` pasan a proyectos propios sin Godot, y las pantallas a usar solo contratos de
  `Core`. Motivos, reglas y garantías: [`ARQUITECTURA_CAPAS.md`](ARQUITECTURA_CAPAS.md).
- Sin cambios de comportamiento, ni en la base de datos ni en los ajustes. El plugin de Android es el mismo binario.
- Pruebas: 279/279 (14 nuevas), `UiClickTest` 123/123, `UiSmokeTest` 33/33, `AudioSmokeTest` y `MetadataSmokeTest` sin
  fallos, benchmarks `OK: 0 violaciones Zero-GC`. `Debug` y `ExportRelease` compilan con `-warnaserror`.
- Exportación de Linux: arranca, crea la base de datos y escanea.
- APK exportado: `versionCode 15`, `versionName 1.1.4`, con la misma firma. Respecto al de la 1.1.3 solo añade los cuatro
  ensamblados nuevos; `libe_sqlite3.so` es idéntica.
- En un emulador de Android 14 se instala encima de la 1.1.3, arranca, carga SQLite y conserva la biblioteca (4 pistas,
  ninguna añadida de nuevo), según el registro. El emulador iba tan lento que no llegó a mostrar la interfaz, tampoco con
  la 1.1.3: en Android no se han comprobado ni la interfaz ni la reproducción de esta versión.
- **Sin verificar en un teléfono.**

### 4.15 Corrección 1.1.5: lo que encontraron las pruebas avanzadas

- Doce fallos corregidos, todos anteriores a la 1.1.5. Lista, efecto y método: [`PRUEBAS_AVANZADAS.md` §3](PRUEBAS_AVANZADAS.md#3-fallos-encontrados).
- El que más se notaba: unos 75 ms de silencio entre dos FLAC seguidos. `UpdatePlayback` guardaba la voz actual antes de que
  `FeedChannel` enlazara la siguiente, y daba por acabada la nueva.
- Sin cambios en la base de datos, los ajustes ni el plugin de Android.
- Pruebas: 712/712, `UiClickTest` 123/123, `UiSmokeTest` 33/33, `AudioSmokeTest`, `MetadataSmokeTest` y la grabación de la app
  sin fallos, benchmarks `OK: 0 violaciones Zero-GC`. `Debug` y `ExportRelease` compilan con `-warnaserror`.
- APK exportado: `versionCode 16`, `versionName 1.1.5`, con la misma firma.
- **Sin verificar en un teléfono.**

## 5. Fuzzing

Aquí se describe el fuzzing determinista de la suite. El guiado por cobertura está en [`PRUEBAS_AVANZADAS.md`](PRUEBAS_AVANZADAS.md#5-fuzzing-guiado-por-cobertura).

Es determinista: las semillas son fijas, así que un fallo se reproduce igual en CI. Cada objetivo
tiene un guardián de tiempo, y un bucle infinito cuenta como fallo.

| Objetivo | Entrada | Requisito comprobado |
|---|---|---|
| `FlacDecoder` | 4 ficheros × 300 mutaciones (bytes aleatorios, truncado, rachas `0xFF`, bit flips en cabecera) + 2000 bloques de basura con y sin `fLaC` | Sin excepciones; muestras finitas en [-1, 1]; nunca más salida que la declarada; seek tras mutación |
| `BasicMetadataReader` (lectura + carátula) | 4 formatos × 300 mutaciones | Sin excepciones; duración ≥ 0; títulos acotados |
| ID3/FLAC con tamaños declarados enormes | ID3 de 256 MB, APIC de 2 GB y PICTURE de 16 MB en ficheros de KB | Sin reservas gigantes (< 64 MB asignados en total) |
| `LrcFormat`, `SmartPlaylistJson`, `SessionStore.Parse`, `AudioFormatSniffer`, `BuildFtsMatch` | 3000 entradas aleatorias de un alfabeto hostil | Sin excepciones |
| `SmartPlaylistJson` | 3000 mutaciones de un documento válido | Resultado válido o error controlado |
| `JsonSettingsStore` | 400 mutaciones | Valores siempre en rango (crossfade 0–12 s, volumen 0–1, EQ finito) — **encontró el fallo 6** |
| Importación M3U8 | 150 ficheros aleatorios o con `../../etc/passwd`, `%00` y líneas de 5000 caracteres | Sin excepciones; coincidencias ≤ entradas |
| `SessionStore` | `int.MaxValue` en cada posición de 32 bits | Nunca reserva una cola gigante |

---

## 6. Auditoría de seguridad y casos límite

### 6.1 Superficie de ataque y mitigaciones

| Amenaza | Mitigación | Verificado por |
|---|---|---|
| Inyección SQL | Todas las consultas usan parámetros (`$x`). La única concatenación son nombres de columna de un `switch` sobre enums, nunca texto del usuario | Revisión (`grep`); pruebas de búsqueda y de listas inteligentes con `' OR 1=1; DROP TABLE` |
| Inyección FTS5 | `BuildFtsMatch` entrecomilla cada palabra (`"x"*`) y duplica comillas, así que operadores como `NEAR`, `OR` o `col:` quedan neutralizados | `Search_FtsPrefixAndMaliciousInput`, fuzzing |
| Path traversal al renombrar | `PathSanitizer` sustituye separadores e inválidos y recorta puntos finales; la pasarela rechaza lo que no sea un nombre simple | `Rename_CannotEscapeTheFolder` (6 variantes) |
| Rutas en `.m3u8` ajenos | La importación solo **empareja** con pistas ya presentes en la biblioteca (ruta exacta o nombre); nunca abre ni crea la ruta indicada | `Playlists_ManualSmartAndM3u8`, fuzzing M3U |
| Ficheros enormes | Límites antes de leer: ajustes 1 MB, LRC 1 MB, M3U 16 MB; tamaños de tags y carátulas acotados | Pruebas de tamaño + fuzzing ID3/FLAC |
| Ficheros corruptos o truncados | Lectores con `Result`. La escritura de tags valida antes de tocar nada; en escritorio confirma con `File.Replace` atómico; en Scoped Storage usa diario + copia de seguridad y verificación | Pruebas de escritura, restauración y recuperación |
| Bucles de enlaces simbólicos | El escáner omite `ReparsePoint` | `Scanner_SurvivesSymlinkLoops` |
| Volumen expulsado | Una raíz inaccesible no poda la biblioteca | `Scanner_IncrementalModifiedDeletedAndEjectedVolume` |
| Borrado accidental | Escritorio: papelera del sistema (`OS.MoveToTrash`), sin borrado definitivo salvo opción explícita. Android: consentimiento de MediaStore | Fase 2 + pruebas de servicio |
| Android: componentes expuestos | Se exportan `MediaButtonReceiver` (botones de auriculares y AVRCP) y, desde la 1.1.0, `PlaybackService`, porque Android Auto tiene que poder conectarse. `isTrustedBrowser` solo acepta como navegadores la propia app, el sistema, las apps preinstaladas y una lista corta, que desde la 1.1.3 debe venir de Google Play; el resto no ve el catálogo | Manifiesto y código del plugin. El filtro no se ha probado en un dispositivo |
| Android: permisos | `READ_MEDIA_AUDIO` (13+), `READ_EXTERNAL_STORAGE` solo ≤ 32, `WRITE_EXTERNAL_STORAGE` solo ≤ 28, servicio en primer plano `mediaPlayback`, notificaciones. Sin `INTERNET` | ídem |
| Secretos | Las contraseñas de keystore nunca van en `export_presets.cfg`. Godot las guarda en `.godot/export_credentials.cfg` o se leen de variables de entorno (§8.2) | Revisión del cfg |
| Datos de usuario en copias de seguridad | `user_data_backup/allow=false` | Preset |

### 6.2 Casos límite cubiertos

Entre otros:

- volumen expulsado en mitad de un escaneo y fichero borrado fuera de la app;
- fichero modificado mientras la app está cerrada;
- edición de una pista que se está reproduciendo por streaming en Scoped Storage (`FileInUse`);
- corte de batería a mitad de una sobrescritura (recuperación al arrancar);
- 10 pistas fallidas seguidas (parada controlada);
- auriculares desconectados (pausa sin reanudación automática);
- cola vacía;
- posiciones `NaN` o `∞` en scroll y en sensores;
- listas de 200 millones de filas;
- sesión truncada o de versión desconocida;
- nombres reservados de Windows (`CON`).

### 6.3 Entrada táctil sintética (pendiente de la Fase 4)

`UiSmokeTest` inyecta eventos reales con `Viewport.PushInput`. Siguen el mismo camino que un dedo
en Android, porque allí `pointing/emulate_mouse_from_touch=true` convierte los toques en ratón.
Se comprueba:

- un arrastre sobre la lista de 200 000 filas la desplaza (con inercia);
- en la carátula (`SwipeArea`): swipe a izquierda, derecha y abajo, toque, doble toque y pulsación larga se reconocen cada uno **una sola vez**;
- un arrastre corto y lento no dispara nada.

---

## 7. Benchmarks de memoria (verificación 0 GC)

```bash
dotnet run -c Release --project tests/MonshouNoMusic.Benchmarks -- --out informe.md   # --quick: 10× menos iteraciones
```

Código de salida `1` si **cualquier** operación marcada Zero-GC asigna un solo byte. Lo usa CI.

### 7.1 Resultados (Linux x64, Xeon 2,1 GHz, 4 núcleos, .NET 10.0.16, GC de estación concurrente; 1.1.0, 23 de diciembre de 2026)

| Área | Operación | ns/op | Bytes/op | GC gen0 | Zero-GC |
|---|---|---:|---:|---:|:---:|
| Core | RingBuffer<float> escribir+leer 4096 muestras | 683.0 | 0.0 | 0 | ✅ |
| Core | ValueStringBuilder (stackalloc) texto + int + double | 93.1 | 0.0 | 0 | ✅ |
| Core | EventChannel.Publish (2 oyentes, struct in) | 39.7 | 0.0 | 0 | ✅ |
| Core | DeferredEventChannel Enqueue+Dispatch | 92.1 | 0.0 | 0 | ✅ |
| Core | Logger.Log interpolado (nivel filtrado) | 12.2 | 0.0 | 0 | ✅ |
| Core | Logger.Log interpolado (encolado al hilo consumidor) | 298.9 | 0.0 | 0 | ✅ |
| Audio | AudioMath.ApplyGain + Peak (4096, SIMD) | 1275.8 | 0.0 | 0 | ✅ |
| Audio | LinearResampler 44.1→48 kHz (1024 frames est.) | 13361.2 | 0.0 | 0 | ✅ |
| Audio | StereoMapper 5.1→estéreo (1024 frames) | 2989.6 | 0.0 | 0 | ✅ |
| Audio | FlacDecoder.Read 4096 frames (16 bit estéreo) | 125321.1 | 0.0 | 0 | ✅ |
| Audio | FlacDecoder.SeekToFrame aleatorio + Read | 797183.1 | 0.0 | 0 | ✅ |
| UI | DominantColorExtractor carátula 256×256 | 78450.3 | 0.0 | 0 | ✅ |
| UI | VirtualListMath ClampScroll + VisibleRange (50k filas) | 31.0 | 0.0 | 0 | ✅ |
| UI | KineticScroller.Step (fling + fricción) | 20.4 | 0.0 | 0 | ✅ |
| UI | OrientationDecider.Update (gravedad + histéresis) | 24.7 | 0.0 | 0 | ✅ |
| UI | GestureMath.ClassifyRelease | 6.0 | 0.0 | 0 | ✅ |
| UI | ColorMath.EnsureContrast (acento sobre AMOLED) | 785.8 | 0.0 | 0 | ✅ |
| UI | DurationLabelCache.Get (etiqueta de progreso) | 10.1 | 0.0 | 0 | ✅ |
| UI | LyricsDocument.FindLineIndex (400 líneas, binaria) | 16.6 | 0.0 | 0 | ✅ |
| Utils | SearchNormalizer.Normalize(span) con acentos | 179.9 | 0.0 | 0 | ✅ |
| Utils | Fnv1a64.Hash ruta de 64 caracteres | 123.6 | 0.0 | 0 | ✅ |
| Utils | PathSanitizer.TrySanitizeFileName (stackalloc) | 54.8 | 0.0 | 0 | ✅ |
| Utils | TimeFormatter.Format (span) | 10.2 | 0.0 | 0 | ✅ |

| Base de datos (SQLite WAL + FTS5, 50 000 pistas) | Tiempo |
|---|---:|
| Insertar 50 000 pistas (lotes, WAL) | 2697 ms |
| Búsqueda FTS5 por prefijo «luna fue» (conteo + página) | 19 ms |
| Página de 100 a mitad de la lista, orden por artista | 2 ms |
| Agrupar álbumes (vista Álbumes) | 238 ms |
| Crear lista inteligente (2 reglas) + estadísticas | 44 ms |
| Firmas de ficheros para escaneo incremental | 80 ms |

Lectura de los números:

- El FLAC se decodifica a unas **740× tiempo real**: 4096 frames son 93 ms de audio y se decodifican en 0,13 ms.
- Un frame de UI a 120 Hz dura 8,3 ms. Scroll, gestos, orientación y etiquetas suman menos de 0,1 µs por frame.

### 7.2 Notas de metodología (honestas)

- **Asignación perezosa del runtime.** La primera vez que el `lock` del logger sufre contención
  con el hilo consumidor, `Monitor` crea su evento de espera: 280 B, una sola vez por proceso. Por
  eso se miden dos rondas y se informa la menor. La segunda ronda da 0 B en todas las operaciones.
- **`AudioSmokeTest` informa de alguna recolección gen0** durante la reproducción (1 en la 1.0.0 con la biblioteca de
  ejemplo; 3 en la 1.1.0 con 12 pistas y una ráfaga de saltos). En la 1.0.0 coincidía con la build de la Fase 4 sobre la misma biblioteca. La causa es la carga de pistas (≈ 3,7 MB en todos los hilos: lectura de ficheros
  y creación de streams nativos), que no es un hot-path. El bombeo de audio, el espectro, el
  progreso y el scroll están medidos a 0 B: benchmarks y 600 frames de UI completa en
  `UiSmokeTest`.

---

## 8. Presets de exportación

Las claves se verificaron contra el código fuente del commit exacto del binario
(`6b1d9928d`): `get_export_options()` de cada plataforma, `EditorExport::_save()` para la
cabecera y `GodotTools/Export/ExportPlugin.cs` para `dotnet/*`. Un script comprobó que **todas** las
claves del fichero existen. Después se exportaron las cinco plataformas con el binario oficial.

| Preset | Plataforma | Salida | Configuración clave |
|---|---|---|---|
| Windows Desktop | `Windows Desktop` | `build/windows/MonshouNoMusic.exe` | x86_64, icono `icon.svg`, metadatos del ejecutable, consola de depuración solo en debug, firma desactivada (ver §8.2) |
| Linux | `Linux` | `build/linux/MonshouNoMusic.x86_64` | x86_64, `.pck` separado |
| macOS | `macOS` | `build/macos/MonshouNoMusic.zip` | **universal** (arm64 + x86_64), `com.monshounomusic.app`, categoría Música, macOS 11+/13+, firma ad-hoc integrada, sin notarizar |
| Android APK | `Android` | `build/android/MonshouNoMusic.apk` | Gradle (obligatorio para el plugin v2), arm64-v8a + x86_64, minSdk 24, targetSdk 36, `com.monshounomusic.app`, categoría Audio, edge-to-edge, sin copia de seguridad de datos |
| Android AAB | `Android` | `build/android/MonshouNoMusic.aab` | Igual que el APK, formato App Bundle para Google Play |

Común a todos:

- excluye `tests/*`, `docs/*`, `android-plugin/*`, `scenes/Diagnostics/*` y `*.md`;
- `dotnet/include_scripts_content=false` y sin símbolos de depuración.

Android solo empaqueta arm64-v8a y x86_64 porque el runtime .NET de Android no tiene objetivos de
32 bits.

### 8.1 Exportaciones reales realizadas

Con el editor oficial `4.8.stable.mono` en modo headless y las plantillas oficiales
`4.8.stable.mono`. La tabla es de la **1.0.0**; Windows, Linux, macOS y AAB no se han vuelto a exportar.
El APK de la 1.1.0 ocupa 181 MiB (190 227 995 bytes), con `versionCode 11`.

| Preset | Resultado | Comprobación |
|---|---|---|
| Linux | 162 MB (binario + `.pck` + `data_*`) | **Ejecutado**: arranca, abre la BD, escanea, monta la UI y se apaga en orden, todo en release |
| Windows | 187 MB | Contiene `e_sqlite3.dll`, el ensamblado y el runtime. **No ejecutado**: no hay Windows en el entorno |
| macOS | 128 MB `.zip` | `.app` universal con `data_*_arm64` y `data_*_x86_64` (cada uno con `libe_sqlite3.dylib`); `Info.plist` correcto. **No ejecutado** |
| APK (debug y release) | 181 MB / 168 MB | `aapt2 dump`: paquete, versionName 1.0.0, targetSdk 36, permisos, ABIs, plugin v2 registrado y servicio `mediaPlayback`. `apksigner verify` OK. **No instalado en un dispositivo** |
| AAB (release) | 78 MB | `base/lib/{arm64-v8a,x86_64}` con `libe_sqlite3.so`; firmado |

El APK pesa más que el AAB porque incluye dos ABIs, cada una con su `libgodot_android.so` de unos
65 MB. Google Play sirve desde el AAB solo la ABI del dispositivo.

### 8.2 Firma

- **Android, release.** Las credenciales no se guardan en el preset. Hay dos opciones:
  - el diálogo de exportación (Godot las guarda en `.godot/export_credentials.cfg`, fuera del control de versiones);
  - variables de entorno: `GODOT_ANDROID_KEYSTORE_RELEASE_PATH`, `GODOT_ANDROID_KEYSTORE_RELEASE_USER` y `GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD`.

  La exportación de prueba usó un keystore desechable creado en `/tmp` y borrado después.
- **Android, debug.** Usa el keystore de depuración del editor (`export/android/debug_keystore`). Los APK entregados
  desde la 1.0.7 usan siempre `build-keys/debug.keystore`, para que cada versión se instale encima de la anterior. Desde la
  1.1.3 se exportan en release con esa misma clave.
- **Windows.** Para firmar con Authenticode: `codesign/enable=true` y el certificado en el diálogo.
  La firma necesita `signtool` (Windows) u `osslsigncode` (Linux/macOS).
- **macOS.** Firma ad-hoc incluida. Para distribuir sin avisos de Gatekeeper:
  - `codesign/codesign=3` (Xcode) o `2` (rcodesign), con certificado Developer ID;
  - `notarization/notarization` con Apple ID o API key.

### 8.3 Exportar desde la línea de comandos

```bash
dotnet build -c ExportRelease
godot --headless --path . --import
godot --headless --path . --export-release "Windows Desktop" build/windows/MonshouNoMusic.exe
godot --headless --path . --export-release "Linux"           build/linux/MonshouNoMusic.x86_64
godot --headless --path . --export-release "macOS"           build/macos/MonshouNoMusic.zip
# Android: SDK (plataforma 36, build-tools) y JDK 17+ configurados en Ajustes del editor → Exportar → Android
godot --headless --path . --install-android-build-template --export-release "Android APK" build/android/MonshouNoMusic.apk
godot --headless --path . --export-release "Android AAB" build/android/MonshouNoMusic.aab
```

Requisito previo: plantillas `4.8.stable.mono` instaladas (Editor → Gestionar plantillas de
exportación). `--install-android-build-template` crea `android/build/` con su `.gdignore`; esa
carpeta es generada y no se versiona.

Al exportar en modo headless, Godot muestra al salir
`ERROR: EditorSettings not instantiated yet … shutdown_adb_on_exit`. Es un aviso del propio editor
durante el apagado y no afecta al resultado: código de salida 0 y artefactos completos.

---

## 9. Integración continua (`.github/workflows/ci.yml`)

| Job | Cuándo | Qué hace |
|---|---|---|
| `quality` | push, PR | `dotnet test` (trx + cobertura) y benchmarks. Falla si algún hot-path asigna. Sube resultados e informe |
| `engine` | push, PR | Descarga Godot 4.8 .NET y compila Debug y ExportRelease con `-warnaserror`. Importa recursos y copia la biblioteca de `tests/Fixtures` a `~/Music`. Ejecuta `AudioSmokeTest` y `MetadataSmokeTest` en headless y `UiSmokeTest` y `UiClickTest` con Xvfb y OpenGL 3 por software |
| `export` | etiquetas `v*` | Instala plantillas, Android SDK 36 y JDK 21. Exporta los 5 presets y sube los binarios. El keystore de release se recibe de los secretos `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_ALIAS` y `ANDROID_KEYSTORE_PASSWORD` y se borra al terminar |

La matriz de `quality` se validó en Linux. Las pruebas que dependen del sistema de ficheros
(symlinks y mayúsculas) ya se adaptan con `OperatingSystem.Is*`. Para activar Windows y macOS basta
con añadirlos a `matrix.os`, pero no se han ejecutado en este entorno.

---

## 10. Límites conocidos

- El entorno de desarrollo no tiene hardware real. La app se ha usado en un Galaxy S25 Ultra (informes de la 1.0.5 y la
  1.0.6, §4.6 y §4.7), pero quedan sin medir: FPS y batería en Android de gama baja o tablets, y la 1.1.0 en un teléfono. Los binarios de Windows y macOS se generaron pero no se ejecutaron. Esto queda como
  QA manual previo a publicar: checklist en `MANUAL_TECNICO.md` §11.
- macOS sin notarizar: la primera apertura requiere «Abrir» desde el menú contextual.
- Heredados de fases anteriores (sin cambios):
  - gapless exacto a la muestra solo entre FLAC de igual frecuencia;
  - teclas multimedia en macOS solo con la ventana enfocada;
  - MPRIS sin `artUrl` y sin informar de la velocidad (`Rate` siempre es 1);
  - frames ID3 comprimidos o cifrados no se conservan al reescribir.

---

## 11. Reproducir toda la verificación

```bash
bash tests/Fixtures/generate_fixtures.sh            # opcional: las muestras ya vienen en el ZIP
dotnet test tests/MonshouNoMusic.Tests -c Release
dotnet run  -c Release --project tests/MonshouNoMusic.Benchmarks
dotnet build MonshouNoMusic.csproj -c Debug && dotnet build MonshouNoMusic.csproj -c ExportRelease
godot --headless --path . --import
godot --headless --path . res://scenes/Diagnostics/AudioSmokeTest.tscn
godot --headless --path . res://scenes/Diagnostics/MetadataSmokeTest.tscn
godot --path . res://scenes/Diagnostics/UiSmokeTest.tscn
godot --path . res://scenes/Diagnostics/UiClickTest.tscn
```
