# FASE 3 — Metadatos, carátulas, letras y playlists

Proyecto: **Monshou No Music** (antes "MusicPlayer"). Godot 4.8 .NET · C# 14 · .NET 10 · `gl_compatibility`.

> **Revisado para la 1.1.1.** El diseño sigue vigente. Cambios posteriores:
>
> - Caché de carátulas (1.0.8): se atiende primero lo último pedido, con un máximo de 160 peticiones en espera, y el disco se
>   limita a 512 MB en escritorio y 192 MB en móvil.
> - Playlists inteligentes (1.0.6): plantillas en el editor. La interfaz ya no se corta en vertical (1.0.9).
> - Las cifras de §2 son las de la Fase 3. Las actuales están en [`FASE_5_PRODUCCION.md`](FASE_5_PRODUCCION.md) §1 y §7.
> - 1.1.1: corregidas la vista Letra y las carátulas de carpeta (`cover.jpg`), que no se mostraban. Ver
>   [`MANUAL_TECNICO.md` §12](MANUAL_TECNICO.md#12-fallos-de-la-110-corregidos-en-la-111).
> - 1.1.4: Metadata es un proyecto propio sin Godot. `ArtworkEditor` y `ArtworkTextureCache` pasan a
>   `src/Platform/GodotEngine/Artwork/`, y la UI los usa con `IArtworkEditorFactory` e `IArtworkCache`
>   ([capas](ARQUITECTURA_CAPAS.md)).

## 0. Cambio de nombre

La app se llama ahora **Monshou No Music**. El cambio es completo, no solo visual:

| Elemento | Antes | Ahora |
|---|---|---|
| Nombre visible (`config/name`, bandeja, MPRIS `Identity`) | MusicPlayer | Monshou No Music |
| Ensamblado, `RootNamespace`, namespaces C# | `MusicPlayer.*` | `MonshouNoMusic.*` |
| Proyecto / solución | `MusicPlayer.csproj/.sln` | `MonshouNoMusic.csproj/.sln` |
| Plugin Android (singleton y carpeta) | `MusicPlayerAndroid` | `MonshouNoMusicAndroid` (`addons/MonshouNoMusicAndroid/`) |
| Paquete Kotlin | `com.musicplayer.android` | `com.monshounomusic.android` |
| Bus MPRIS (Linux) | `org.mpris.MediaPlayer2.musicplayer` | `org.mpris.MediaPlayer2.monshounomusic` |
| Log | `musicplayer.log` | `monshounomusic.log` |

Consecuencia: Godot guarda los datos en `app_userdata/Monshou No Music/` (en Linux
`~/.local/share/godot/app_userdata/Monshou No Music/`). Como aún no hay usuarios, la biblioteca
anterior simplemente se vuelve a escanear. Los AAR del plugin se han recompilado con el nuevo paquete.

## 1. Qué se entrega

```
src/Core/Domain/MetadataEdit.cs              ArtworkEdit, TagEdit, TrackMetadataPatch
src/Core/Contracts/Metadata/*.cs             IMetadataWriter, IMetadataEditor, IArtworkCache, IArtworkSource,
                                             IArtworkInvalidator, IPlaylistRepository, IPlaylistInterop, ILyricsProvider
src/Metadata/Writing/                        Escritura atómica de tags
  TagFileRewriter.cs                         Orquestador: temporal → verificación → confirmación atómica
  FlacTagWriter.cs  OggVorbisTagWriter.cs  Mp3TagWriter.cs  WavTagWriter.cs
  Id3v2TagBuilder.cs  VorbisCommentBuilder.cs  TagWriteModel.cs  MetadataSanitizer.cs
  OverwriteJournal.cs                        Copia de seguridad + diario para Scoped Storage
  StreamCopy.cs
src/Metadata/Editing/MetadataEditService.cs  Edición individual y por lotes (BD + eventos + caché)
src/Metadata/Lyrics/LrcFormat.cs             Parser/serializador LRC
src/Metadata/Lyrics/LrcLyricsProvider.cs     Carga/guarda/borra .lrc
src/Metadata/Artwork/ArtworkCropMath.cs      Matemática del recortador (pura, testeable)
src/Platform/GodotEngine/Artwork/ArtworkEditor.cs        Editor/recortador (Godot Image)
src/Platform/GodotEngine/Artwork/ArtworkTextureCache.cs  Caché LRU de ImageTexture (memoria + disco)
src/Metadata/Artwork/LibraryArtworkSource.cs
src/Storage/Playlists/SqlitePlaylistRepository.cs
src/Storage/Playlists/SmartPlaylistQuery.cs  Reglas → SQL parametrizado + JSON
src/Storage/Playlists/M3u8PlaylistInterop.cs Importar/exportar .m3u8/.m3u
src/Utils/Text/TextSanitizer.cs
src/UI/Diagnostics/MetadataSmokeTest.cs + scenes/Diagnostics/MetadataSmokeTest.tscn
android-plugin/…/MediaStoreHelper.kt         overwrite(): reescritura vía ContentResolver ("rwt")
```

Modificados: `AppBootstrap` (compone la fase), `PlaybackController` (carátula en la notificación),
`BasicMetadataReader` (carátula dentro del chunk `id3 ` de WAV), `LibraryScanner` (clave de
carátula = ruta + mtime), `SqliteLibraryRepository` (`FindByFileNameAsync`, transacciones con
resultado), `AtomicFile` (`CreateTempPath`, `CommitTemp`, `ReplaceWithCopyOf`),
`IPlatformFileGateway` (`CanReplaceInPlace`, `OverwriteContentAsync`) y sus dos implementaciones,
`AppEventHub` (eventos `ArtworkLoaded`, `PlaylistChanged`, `LyricsChanged`).

## 2. Verificación realizada

**Compilación:** `dotnet build` en Debug y ExportRelease con 0 avisos y 0 errores
(`AnalysisLevel=latest-recommended`). Plugin Android: `assembleDebug assembleRelease lintRelease` OK.

**Batería de 125 comprobaciones** (programa de consola que compila las capas Core/Utils/Metadata/Storage
contra ficheros generados con ffmpeg y metaflac), todas superadas:

- Escritura de tags en FLAC, Ogg Vorbis, MP3 y WAV, en los dos modos de confirmación
  (reemplazo atómico y sobrescritura tipo Scoped Storage): título con `ñ`, kanji y emoji, artista,
  álbum-artista, álbum, género, año, pista/total, disco/total, comentario y letra multilínea.
- Tras cada escritura: relectura con nuestro lector, **ffmpeg decodifica el fichero sin un solo error**,
  `flac -t` valida el MD5 del audio FLAC (audio intacto bit a bit), ffprobe ve los tags, la duración no
  cambia y la carátula embebida coincide byte a byte.
- Claves no gestionadas conservadas (ReplayGain, MusicBrainz, ISRC…).
- Segunda edición: quitar carátula y vaciar campos.
- FLAC corrupto rechazado con el original **intacto byte a byte**; año fuera de rango rechazado.
- Editor: BD actualizada, nueva clave de carátula, invalidación de caché, el escáner no relee el fichero
  editado, FTS refleja el título nuevo, pista > total rechazada, `FileInUse` si se está leyendo en streaming
  con Scoped Storage, edición por lotes 5/5.
- LRC: varias marcas por línea, `[offset:]`, marcas por palabra, orden estable, búsqueda binaria,
  ida y vuelta, Latin-1 de respaldo, `.lrc` hermano atómico, copia privada cuando no se puede escribir junto
  al audio, borrado.
- Recortador: encaje, zoom anclado, desplazamiento limitado, rotaciones reversibles, NaN.
- Playlists manuales: insertar en posición, ids inexistentes descartados, mover, quitar con duplicados y
  fuera de rango, cascada al borrar una pista de la biblioteca con posiciones recompactadas, estadísticas,
  renombrar.
- Playlists inteligentes: AND/ANY, duración, "últimos N días", formato, **inyección SQL neutralizada**,
  operador incompatible rechazado, JSON ida y vuelta y JSON corrupto controlado.
- M3U8: exportación relativa, importación de lo exportado, lista "ajena" con BOM, CRLF, rutas de Windows,
  `file://` con `%20`, URL `http://` ignorada y entradas inexistentes informadas.

**Rendimiento (biblioteca sintética de 50 000 pistas, CPU de contenedor):**

| Operación | Tiempo |
|---|---|
| Crear playlist inteligente de 3 reglas + estadísticas (1 666 pistas) | 8–10 ms |
| Página de 100 ids de esa playlist | 5–7 ms |
| Añadir 10 000 pistas a una playlist manual | 53–84 ms |
| Mover una pista dentro de 10 000 | 63–90 ms |
| Exportar 10 000 entradas a .m3u8 | 236–301 ms |
| Importar 10 000 entradas | ~670 ms |

**Pruebas de humo dentro de Godot 4.8 (headless):**

- `MetadataSmokeTest`: recorta una carátula real (300×300 → rotar, voltear, zoom 1,5 → JPEG 200×200),
  escribe tags y carátula en copias de los 4 formatos, crea playlists y exporta .m3u8, carga 2 carátulas
  por la caché (texturas 256×256) y comprueba que **100 000 `TryGet` asignan 0 bytes**. Salida 0.
- `AudioSmokeTest` de la Fase 2 sigue pasando (GC gen0 = 0 durante la reproducción, sin fugas al salir).

## 3. Escritura atómica de tags

### 3.1 Flujo (`TagFileRewriter`)

1. **Validación** (`MetadataSanitizer`): quita caracteres de control y nulos (rompen ID3/Vorbis),
   normaliza saltos de línea, limita longitudes (1 024 por campo, 256 KiB de letra), año 1000–2999,
   pista ≤ total, disco ≤ total. Las carátulas se validan por **contenido** (solo JPEG/PNG se incrustan).
2. **Detección de formato por contenido**, no por extensión.
3. **Espacio libre**: tamaño del fichero + carátula + 4 MiB de margen.
4. **Generación del fichero completo** en un temporal:
   - mismo directorio (`.nombre.pid.tick.mp-tmp`) si la plataforma permite reemplazar, o
   - `cache/tagwrite/` en Android 10+ cuando el fichero no es de la app.
5. **Verificación** releyendo el temporal con el lector de la app: mismo formato, duración ±0,6 s,
   campos editados idénticos, carátula presente/ausente según lo pedido. Si algo no cuadra, se aborta
   sin tocar el original.
6. **Confirmación**:
   - `File.Replace(temp, original, backup)` (atómico; en FAT/exFAT se cae a `File.Move` con
     sobrescritura) — desktop, Android ≤ 9 y ficheros propios.
   - Scoped Storage: `OverwriteJournal` (ver 3.3).
7. Se avisa al MediaScanner (Android) y se devuelve tamaño, mtime y nueva clave de carátula.

El temporal se borra siempre (`finally`). Los temporales huérfanos de un cierre brusco se eliminan
al arrancar.

### 3.2 Formatos

| Formato | Estrategia |
|---|---|
| **FLAC** | Se reconstruye la cadena de bloques: STREAMINFO primero, SEEKTABLE/APPLICATION/CUESHEET y bloques desconocidos intactos, VORBIS_COMMENT nuevo, PICTURE sustituido o conservado, 8 KiB de PADDING al final. Los frames de audio se copian bit a bit. Un ID3v2 antepuesto (no estándar) se elimina porque tendría prioridad sobre los comentarios editados. |
| **Ogg Vorbis** | Se sustituye el paquete de comentarios y se **repaginan** las cabeceras 2 y 3 (lacing de 255, máx. 255 segmentos por página, granule 0/-1). Las páginas de audio se copian y solo se corrige su número de secuencia y su **CRC Ogg** (polinomio 0x04C11DB7). Cada página leída se valida por CRC. Carátula como `METADATA_BLOCK_PICTURE` en base64. Flujos multiplexados durante las cabeceras (Ogg Skeleton) se rechazan sin tocar nada. |
| **MP3** | Etiqueta **ID3v2.4** nueva en UTF-8 con 2 KiB de relleno; se eliminan las ID3v2 iniciales (incluso varias seguidas). Los frames MPEG se copian intactos. Si existía **ID3v1** se actualiza (Latin-1, 30 caracteres, género por índice). APEv2 final se conserva. |
| **WAV** | Se copian todos los chunks salvo `LIST/INFO` e `id3 `, y se añaden al final un `LIST/INFO` nuevo (compatibilidad con Explorer) y un chunk `id3 ` ID3v2.4 completo (álbum-artista, letra y carátula). Corrige tamaños de `data` inválidos (0/0xFFFFFFFF de grabaciones en streaming). RF64/>4 GiB: no soportado (error claro). |

**Conservación de datos:** todo lo que el editor no gestiona sobrevive. En Vorbis se conservan las
entradas cuyas claves no son de la lista gestionada (`TITLE, ARTIST, ALBUMARTIST, ALBUM, GENRE,
COMPOSER, COMMENT, LYRICS, DATE, TRACKNUMBER/TOTAL, DISCNUMBER/TOTAL` y sinónimos). En ID3 se
conservan los frames no gestionados; los de v2.3 se convierten a v2.4 (TORY → TDOR; se descartan
los obsoletos TYER/TDAT/TIME/TRDA/TSIZ/RVAD/EQUA). Los frames comprimidos, cifrados o agrupados no
pueden conservarse con garantías y se descartan, igual que las etiquetas ID3v2.2.

### 3.3 Android 10+ (Scoped Storage)

No se puede hacer `File.Replace` sobre ficheros de otras apps. El contenido se reescribe in situ con
`ContentResolver.openFileDescriptor(uri, "rwt")` (nuevo método Kotlin `overwriteMedia`). Para que un
corte de batería no deje la pista corrupta, `OverwriteJournal`:

1. copia el original a `cache/tagwrite/<id>.bak` y escribe un diario `<id>.journal`;
2. sobrescribe y verifica tamaño + relectura;
3. si falla, restaura desde la copia;
4. al arrancar, `TagFileRewriter.RecoverInterruptedAsync` revisa diarios pendientes: si el fichero no
   está ni en su versión nueva ni en la original, lo restaura.

Si el fichero pertenece a otra app, Android 11+ muestra el diálogo del sistema
(`MediaStore.createWriteRequest`) y la operación se repite al aceptar; Android 10 usa
`RecoverableSecurityException`. La copia de cientos de MB se ejecuta siempre fuera del hilo principal.

**Pista sonando:** MP3/Ogg/WAV se cargan enteros en memoria, así que pueden editarse mientras suenan.
FLAC se lee en streaming desde disco: en desktop el reemplazo es seguro (el decodificador conserva el
fichero antiguo abierto), pero en Scoped Storage la sobrescritura in situ corrompería la lectura, así
que se devuelve `ErrorCode.FileInUse` y la UI pide pausar o cambiar de pista.

### 3.4 Servicio de edición (`IMetadataEditor`)

- `SaveAsync(track, metadata, artwork)`: una pista.
- `SaveBatchAsync(tracks, patch, artwork, progress)`: varias; `TrackMetadataPatch` solo aplica los
  campos no nulos (p. ej. fijar álbum y año a un disco completo).
- Escrituras serializadas, BD actualizada con la nueva firma (tamaño + mtime) para que el escáner no
  relea el fichero, carátula antigua invalidada, eventos `FileOperationCompleted` y `LibraryChanged`.

## 4. Carátulas

### 4.1 Editor/recortador (`ArtworkEditor` + `ArtworkCropMath`)

- Carga JPEG, PNG, WebP o BMP (detectado por contenido; máx. 32 MiB y 8192 px por lado).
- Recorte **cuadrado**: encaje inicial, zoom anclado al punto de pellizco/rueda (`ZoomCrop`),
  desplazamiento (`PanCrop`, con `ScreenToSource` para convertir píxeles de pantalla), rotación
  90° en ambos sentidos y volteo horizontal manteniendo el recorte equivalente.
- `CreatePreviewTexture()` (hilo principal) para mostrar la imagen bajo el marco.
- `Export(maxSize = 1000, Jpeg|Png, calidad)`: recorta, reduce con Lanczos (nunca amplía) y codifica.
  El resultado es un `ArtworkEdit` listo para `IMetadataEditor.SaveAsync`.

APIs de Godot utilizadas (verificadas por reflexión sobre `GodotSharp 4.8.0`): `Image.Load*FromBuffer(ReadOnlySpan<byte>)`,
`GetRegion(Rect2I)`, `Resize(w, h, Image.Interpolation.Lanczos)`, `Rotate90(ClockDirection)`, `FlipX()`,
`Convert(Image.Format.Rgb8)`, `SaveJpgToBuffer(float)`, `SavePngToBuffer()`, `ImageTexture.CreateFromImage`.

### 4.2 Caché LRU (`ArtworkTextureCache : IArtworkCache<ImageTexture>`)

```
TryGet (memoria, 0 asignaciones) ──fallo──▶ Request ──▶ worker: miniatura en disco (cache/artwork/<clave>_<tamaño>.jpg)
                                                        └─no existe─▶ IArtworkSource (fichero de audio) → recorte central → Lanczos → JPEG a disco
                                     Pump() en el hilo principal ◀── Image decodificada
                                     ImageTexture.CreateFromImage (máx. 2–4 por frame) → LRU → ArtworkLoadedEvent
```

- Tamaños normalizados a 64/128/256/512/1024 px para maximizar aciertos.
- LRU con arrays preasignados y lista doblemente enlazada de índices: `TryGet` no asigna
  (medido: 100 000 llamadas = 0 bytes).
- Doble límite: número de entradas (512 desktop / 256 móvil) y bytes de VRAM (128 MiB / 48 MiB).
- Peticiones duplicadas agrupadas; decodificación en 1–2 hilos; subida a GPU limitada por frame
  para que el scroll no dé tirones.
- **Claves:** `hash(ruta) + mtime`. Cualquier edición cambia la clave, así que nunca se muestra una
  miniatura antigua; además `Invalidate` borra las variantes en memoria y disco.
- La UI escucha `Events.ArtworkLoaded` (o vuelve a llamar a `TryGet` al recibirlo).

### 4.3 Carátula en la notificación

`PlaybackController` extrae la carátula de la pista actual en segundo plano y la envía a la sesión
multimedia (notificación y pantalla de bloqueo de Android), solo si la pista sigue siendo la actual. Entre pistas del
mismo álbum no parpadea (1.0.8).

## 5. Letras `.lrc` (`LrcLyricsProvider`)

- **Formatos:** `[mm:ss]`, `[mm:ss.x/xx/xxx]`, `[mm:ss:xx]`, varias marcas por línea, `[ti:] [ar:] [al:]
  [offset:±ms]`, LRC mejorado (marcas `<mm:ss.xx>` por palabra, se eliminan del texto). Sin marcas →
  letra no sincronizada. Codificación: BOM UTF-8/UTF-16, UTF-8 o Latin-1. Máx. 1 MiB.
- **Carga:** ruta guardada en la BD → `.lrc` junto al audio (`.lrc/.LRC/.Lrc`) → copia privada de la
  app → letra embebida (USLT/LYRICS; si tiene marcas se trata como LRC).
- **Guardado:** atómico junto al audio si la plataforma lo permite; si no (Android 10+ sin acceso al
  directorio), en `datos/lyrics/<hash>.lrc`, que también se consulta al cargar. La ruta queda en la BD.
- `LyricsDocument.FindLineIndex(segundos)`: búsqueda binaria sin asignaciones para resaltar la línea
  activa a 60/120 FPS.

## 6. Playlists

### 6.1 Manuales

Tabla `playlist_items(playlist_id, position, track_id)` con `ON DELETE CASCADE`. Cada mutación
(añadir en posición, sustituir, quitar, mover) lee el orden, lo cambia en memoria y lo reescribe en
**una transacción** que comparte el cerrojo de escritor del repositorio (WAL = un escritor). Así las
posiciones siempre son 0..N-1, aunque se borren pistas de la biblioteca. Ids inexistentes se descartan
sin romper la clave foránea. Límite: 100 000 pistas por lista.

### 6.2 Inteligentes

`SmartPlaylistDefinition` (reglas AND/ANY, orden, límite) se guarda como JSON (`Utf8JsonWriter`, sin
reflexión) y se evalúa al vuelo, siempre al día con la biblioteca.

| Campo | Operadores | Valor |
|---|---|---|
| Título, Artista, Álbum-artista, Álbum, Género, Ruta | igual, distinto, contiene, no contiene, empieza por | texto (sin distinguir mayúsculas) |
| Año, Pista, Disco, Reproducciones, Valoración, Bitrate, Frecuencia | igual, distinto, mayor, menor | entero |
| Duración | igual, distinto, mayor, menor | segundos (admite decimales) |
| Fecha de alta, Última reproducción | en los últimos N días, antes/después de | días / `aaaa-mm-dd` |
| Formato | igual, distinto | `Mp3`, `OggVorbis`, `Wav`, `Flac` |

Columnas y operadores salen de listas blancas; los valores van siempre como parámetros SQL
(`LIKE … ESCAPE '!'` con escapado de `% _ !`). Una definición dañada en la BD no rompe la app: la lista
aparece vacía.

### 6.3 `.m3u8`

- **Exportar:** `#EXTM3U`, `#PLAYLIST:nombre`, `#EXTINF:segundos,Artista - Título`, rutas relativas a la
  carpeta del fichero cuando comparten volumen; escritura atómica.
- **Importar:** BOM, CRLF/LF, `#EXTINF` (también con atributos `tvg-*`), `#PLAYLIST`, rutas absolutas,
  relativas, de Windows, `file://` con escapes. Resolución: ruta exacta → misma ruta sin mayúsculas →
  **nombre de fichero** (útil para listas hechas en otro PC), desempatando por la duración de `#EXTINF`.
  Las URL remotas se ignoran (app offline). El resultado informa de cuántas entradas se encontraron y
  cuáles faltan.

## 7. Uso desde la UI (Fase 4)

```csharp
var services = AppBootstrap.Instance!.Services;
var editor   = services.Get<IMetadataEditor>();
var covers   = services.Get<IArtworkCache<ImageTexture>>();
var lyrics   = services.Get<ILyricsProvider>();
var lists    = services.Get<IPlaylistRepository>();
var m3u      = services.Get<IPlaylistInterop>();

// Recortar y guardar una carátula
using var crop = services.Get<IArtworkEditorFactory<ImageTexture>>().Create();
crop.LoadFile(pathElegido);
crop.ZoomCrop(1.2f, 0.5f, 0.5f);
Result<ArtworkEdit> art = crop.Export();
MetadataEditOutcome r = await editor.SaveAsync(track, track.Metadata with { Title = "Nuevo" }, art.Value, ct);

// Fila de lista virtualizada (hot-path, sin asignaciones)
if (!covers.TryGet(track.Artwork, 128, out ImageTexture? tex)) covers.Request(track.Artwork, track.Id, 128);
```

## 8. Probar

```bash
dotnet build
godot --headless --path . res://scenes/Diagnostics/MetadataSmokeTest.tscn   # 0 = OK
godot --headless --path . res://scenes/Diagnostics/AudioSmokeTest.tscn      # Fase 2
```

`MetadataSmokeTest` usa la biblioteca real pero **solo escribe en copias temporales**, nunca en tus pistas.

## 9. Límites conocidos

- Formatos de escritura: los mismos cuatro que se reproducen (FLAC, Ogg Vorbis, MP3, WAV).
- Ogg con varios flujos multiplexados durante las cabeceras y WAV RF64 (> 4 GiB) se rechazan con un
  error claro, sin tocar el fichero.
- Frames ID3 comprimidos/cifrados/agrupados y etiquetas ID3v2.2 no se conservan al reescribir.
- Exportar `.m3u8` en Android a carpetas de otras apps requiere un destino escribible.
- MPRIS (Linux) no publica la carátula (`mpris:artUrl`), tampoco en la 1.1.0.

## 10. Siguiente fase

Fase 4: interfaz completa (temas + color dominante de la carátula, lista virtualizada, biblioteca,
reproductor, visualizador, editor de metadatos/carátula con este motor, ecualizador, rutas/ajustes,
gestos y rotación por sensores).
