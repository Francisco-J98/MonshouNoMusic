# Pruebas avanzadas: qué está demostrado y qué no

**Monshou No Music 1.1.5** · 28 de diciembre de 2026 · Linux x86-64, .NET 10, Godot 4.8 .NET

Las pruebas unitarias comprueban lo que se le ocurrió a quien las escribió. Este documento recoge cuatro técnicas que
buscan lo que a nadie se le ocurrió, y separa **lo que se ha visto ocurrir al ejecutar la app** de lo que no se ha comprobado.

1. [Demostrado en ejecución real](#1-demostrado-en-ejecución-real)
2. [No demostrado](#2-no-demostrado)
3. [Fallos encontrados](#3-fallos-encontrados)
4. [Pruebas diferenciales](#4-pruebas-diferenciales)
5. [Fuzzing guiado por cobertura](#5-fuzzing-guiado-por-cobertura)
6. [ASan y UBSan](#6-asan-y-ubsan)
7. [Mutación de las pruebas](#7-mutación-de-las-pruebas)
8. [Cómo repetirlo](#8-cómo-repetirlo)

---

## 1. Demostrado en ejecución real

Cada fila es algo que se ejecutó y se midió, con el código de la 1.1.5 salvo donde se indica.

### Lo que suena

La app se ejecuta dentro de Godot, con su base de datos, su escáner, su cola y su motor de audio, y se graba lo que sale del
mezclador (`tests/Differential/playback.py`). La salida fue un servidor PulseAudio real con un dispositivo nulo: funciona a
velocidad normal, pero no hay altavoz.

| Qué hace | Cómo se vio |
|---|---|
| Un FLAC de 16 bits suena **idéntico al original, bit a bit** | Diferencia máxima 0 en 9 s de estéreo a 44,1 kHz |
| Tres FLAC cortados de una misma toma se encadenan **sin perder ni repetir una muestra** | La grabación es la toma original, uniones incluidas |
| Un WAV de 16 bits suena igual que el original | Diferencia máxima 7,4 millonésimas, menos de medio paso de 16 bits |
| La unión entre dos WAV no es exacta | Se solaparon 4,5 ms |
| MP3 y Ogg Vorbis suenan igual que con FFmpeg | La diferencia queda 120 dB y 135 dB por debajo de la señal |
| El fundido de 2 s mantiene el nivel | Las pistas se solapan 1,88 s y el nivel solo varía 1,3 dB en todo el recorrido |

Las medidas son sin ecualizador, ReplayGain ni cambio de velocidad, y con el volumen al máximo.

### Lo que lee y escribe

| Qué hace | Cómo se vio |
|---|---|
| Decodifica FLAC igual que libFLAC, el decodificador oficial | 1 426 archivos generados al azar: todas las muestras iguales y todos los saltos exactos. Además, 190 archivos dañados que libFLAC acepta enteros suenan igual |
| Lee etiquetas, duración, frecuencia y canales igual que Mutagen y FFprobe | 600 archivos y 9 000 comprobaciones, sin diferencias. 89 archivos más con variantes poco comunes |
| Al editar etiquetas, el audio no cambia | 800 archivos editados y 22 948 comprobaciones: Mutagen lee lo escrito y el MD5 del audio es el mismo |
| Cancelar, cortar o rechazar una edición deja el archivo como estaba | Pruebas sobre archivos y SQLite reales, con el reemplazo saboteado a mitad |
| Un archivo dañado no cierra la app ni la bloquea | 14,9 millones de entradas mutadas en la ronda final, sin fallos ni bloqueos |

### La app entera

| Qué hace | Cómo se vio |
|---|---|
| Arranca, busca la música y la reproduce | `AudioSmokeTest`: toda la biblioteca de ejemplo, fundidos, pausa y una ráfaga de 40 saltos |
| La interfaz responde a clics y toques | `UiClickTest`: 123 comprobaciones de 123 sobre la app arrancada como en producción. `UiSmokeTest`: 33 de 33 |
| Edita etiquetas y carátulas | `MetadataSmokeTest`, sobre copias |
| Reproducir, desplazarse por listas y dibujar el espectro no asignan memoria | Benchmarks: 23 de 23 a 0 bytes por operación |
| La versión exportada para Linux arranca y busca música | Ejecutada sin ventana: crea la base de datos, añade 4 canciones, descarta el archivo dañado y conserva la biblioteca al volver a abrir |
| La salida de audio de Android se recupera de cortes, aperturas fallidas y dispositivos congelados | El código C real contra un AAudio **simulado**, con ASan, UBSan y TSan |
| El APK se instala encima de la versión anterior y conserva la biblioteca | Emulador de Android 14, con la **1.1.4**. El de la 1.1.5 solo se ha compilado y comprobado por fuera: versión, firma y que no lleva modo depuración |

## 2. No demostrado

No hay ninguna prueba que lo desmienta, pero tampoco nadie lo ha visto funcionar en esta versión.

| Qué | Por qué |
|---|---|
| **Cualquier cosa en un teléfono real:** sonido, pantalla bloqueada, notificación, giro, tacto, batería | No hay teléfono en el entorno de pruebas. Ninguna versión desde la 1.1.2 se ha probado en uno |
| Bluetooth, auriculares y altavoces externos | Hace falta el aparato. El arreglo de las paradas de la 1.1.2 sigue pendiente de confirmar |
| La interfaz en Android | El emulador iba tan lento que no llegó a dibujarla |
| Android Auto | Hace falta un coche o su simulador |
| Windows y macOS | Se exportan con la misma configuración, pero no se han ejecutado |
| Lo que se oye por un altavoz | Se midió la mezcla, no el sonido en el aire |
| FLAC de 24 y 32 bits dentro de la app | El decodificador sí está comprobado; la grabación de la app se hizo con 16 bits |
| Unión sin pausas entre MP3, Ogg y WAV en Android | En Linux el error fue de pocos milisegundos. En Android depende del tamaño de bloque del teléfono |
| Uso continuado durante horas | La grabación más larga duró 27 s |

**Límites del método.** Una prueba diferencial solo muestra que dos programas coinciden en los archivos probados. El fuzzing
que no encuentra nada no demuestra que no haya fallos. Un cambio que sobrevive en la mutación señala un hueco en las pruebas,
no un fallo de la app.

## 3. Fallos encontrados

Todos estaban en versiones ya entregadas, con las 279 pruebas de la 1.1.4 en verde. Todos están corregidos y tienen prueba.

| Fallo | Qué notaba quien usa la app | Lo encontró |
|---|---|---|
| Al enlazar dos FLAC, el motor tomaba el fin de la primera por el de la segunda, la descartaba y la volvía a empezar | **Silencio de unos 75 ms entre canciones FLAC**, aunque la app prometía cero | Grabar la app |
| El canal «diferencia» de un FLAC estéreo de 32 bits necesita 33 y se leía con 32 | Ruido en esos archivos, que son raros | Diferencial con libFLAC |
| Un FLAC dañado podía dar muestras millones de veces por encima del máximo | Un estallido a todo volumen (el limitador final lo recortaba) | AFL++ |
| Un WAV rellenado con ceros al final no se podía editar | Error al guardar etiquetas | AFL++ |
| Varias marcas de tiempo separadas por espacios en un `.lrc` | Se veían como parte de la letra | AFL++ |
| Las líneas como `[Coro: todos]` se tomaban por etiquetas | Desaparecían de la letra | AFL++ |
| Al editar un MP3 con etiquetas ID3v2.2 (iTunes antiguo) se perdía lo que el editor no gestiona | **Desaparecían la carátula** y el ReplayGain | Matriz de etiquetas |
| Con dos etiquetas ID3 seguidas, solo se conservaba lo extra de la primera | Podía desaparecer la carátula | Matriz de etiquetas |
| Un FLAC con una etiqueta ID3 delante mostraba la ID3 y no la suya | Datos antiguos tras editarlo con otro programa | Matriz de etiquetas |
| En Ogg con varias imágenes se mostraba la primera y no la portada | Carátula equivocada | Matriz de etiquetas |
| El total de pistas o discos se perdía si faltaba el número, y una pista por encima de 255 se guardaba como 255 en ID3v1 | Datos incompletos | Matriz de etiquetas |
| La tasa de bits de un WAV enorme se desbordaba | Un número negativo en los detalles | Aritmética comprobada |
| El desplegable de unidades del diálogo de archivos crecía con la ruta | En un teléfono en vertical, el diálogo de importar listas podía salirse de la pantalla | Repetir las pruebas de clics en GitHub, con otra carpeta de usuario |

## 4. Pruebas diferenciales

`tests/Differential/differential.py` genera archivos al azar con una semilla y compara la app con programas escritos por otras
personas. Si no coinciden, uno de los dos se equivoca.

| Modo | Se compara con | Qué varía |
|---|---|---|
| `decode` | `flac` (libFLAC) y FFmpeg | De 8 a 32 bits, de 1 a 8 canales, frecuencias, tamaños de bloque, niveles y codificador. También los saltos contra la lectura seguida |
| `read` | Mutagen y FFprobe | MP3, Ogg, FLAC y WAV con textos en varios alfabetos, etiquetas repetidas, carátulas y ReplayGain |
| `write` | Mutagen, FFmpeg y `flac -t` | Lo que escribe la app lo lee Mutagen; el MD5 del audio decodificado es el mismo antes y después |
| `corpus` | libFLAC | Los FLAC que inventa el fuzzer, con las sumas de control corregidas. Si libFLAC los acepta, deben sonar igual |

`make_tag_matrix.py` construye 89 archivos con variantes que casi nadie genera hoy: ID3v2.2, cuatro codificaciones de texto,
«unsynchronisation», cabeceras extendidas, tamaños mal escritos por iTunes antiguo, VBRI, y MPEG 1, 2 y 2.5. Lo esperado sale
de Mutagen y FFprobe. Con cada uno se comprueba la lectura, que editar el título no cambie nada más y que repetir la edición
no cambie ni un byte.

## 5. Fuzzing guiado por cobertura

AFL++ muta archivos y conserva los que ejecutan código nuevo. En C#, SharpFuzz instrumenta los ensamblados de producción. No
basta con que no se cierre: cada objetivo comprueba propiedades.

| Objetivo | Qué se exige |
|---|---|
| `flac` | Muestras dentro del rango, y que saltar a un punto dé lo mismo que llegar leyendo. Sin comprobar sumas de control, para que las mutaciones lleguen al decodificador |
| `tags` | Leer no falla; si se puede editar, lo escrito se vuelve a leer igual y repetir la edición no cambia nada |
| `text` | Letras `.lrc` y listas `.m3u8`: guardar y volver a leer conserva el contenido |

| Ronda | Ejecuciones | Resultado |
|---|---:|---|
| 1 | 1,5 millones | 92 entradas con fallo, de dos causas: muestras fuera de rango en FLAC y letras que cambiaban al guardarlas |
| 2, con esas dos corregidas | 5,9 millones | 2 entradas, una causa: WAV rellenado con ceros |
| 3, con todo corregido, 25 minutos por objetivo | **14 940 753** | **0 fallos, 0 bloqueos** |

De los FLAC inventados por el fuzzer, libFLAC acepta 196. 190 suenan igual en la app. En 4 faltan tramas: `flac` rellena el hueco con
silencio y la app sigue con la siguiente. En 2 la app descarta una trama cuyas muestras no caben en 32 bits.

## 6. ASan y UBSan

AddressSanitizer y UndefinedBehaviorSanitizer se insertan al compilar C y C++. **Están activos en el único código C propio de
la app**, `audio_output.c`, la salida de audio de Android:

- `fuzz.sh` lo compila con `AFL_USE_ASAN=1` y `AFL_USE_UBSAN=1`. Cada entrada es una secuencia de órdenes (reproducir, pausar,
  cortar el dispositivo, fallar al abrir, congelarse) con un reloj simulado, así que cada caso se repite siempre igual.
- 25 minutos: **1 054 584 ejecuciones, 0 fallos**. AFL++ apuntó 11 entradas lentas con el PC saturado; repetidas, las 803
  entradas guardadas terminan en 9 s en total, sin errores ni fugas de memoria.
- Para saber si el arnés sirve, se le metieron 12 fallos a propósito. **Detectó los 12.**
- `run.sh` pasa además con ASan, UBSan y ThreadSanitizer (16 de 16).

**En C# no se pueden activar.** El código lo compila .NET, no clang, y .NET ya comprueba cada acceso a memoria: un índice fuera
de rango lanza una excepción en el acto. La app no tiene bloques `unsafe`. Lo equivalente a UBSan es el desbordamiento de
enteros, que .NET no vigila por defecto. Se compiló una copia con `CheckForOverflowUnderflow` y se le pasaron las entradas del
fuzzer: apareció un desbordamiento, ya corregido, y el resto son intencionados (sumas de control y conversiones).

Una nota para el futuro: `Clear` en `audio_output.c` no espera a la escritura en curso, así que un bloque ya descartado podría
llegar a sonar. Godot 4.8 no llama nunca a esa función en el reproductor (comprobado en su código), y por eso no se ha tocado.

## 7. Mutación de las pruebas

Stryker cambia el código a propósito (un `<` por `<=`, una condición negada, una línea borrada) y vuelve a pasar las pruebas. Si
ninguna falla, esa línea no estaba vigilada.

| Código | Cambios probados | Detectados antes | Detectados ahora |
|---|---:|---:|---:|
| Decodificador FLAC | 938 | 61 % | **79 %** |
| Metadatos | 3 210 | 42 % | **62 %** |
| Núcleo (`Core`) | 770 | 38 % | **57 %** |

En metadatos, los cambios en líneas que ninguna prueba ejecutaba bajaron de 703 a unos 200. `Storage`, `Utils`, la cola de
reproducción, la interfaz y el motor de audio **no se han medido** con esta técnica.

De ahí salieron pruebas que faltaban: comparar las primitivas con su equivalente de .NET durante miles de operaciones, y
comprobar que la canción se conserva si la escritura miente, se corta a medias, se cancela o Android niega la restauración.

El objetivo no es el 100 %. Parte de los cambios que sobreviven no alteran nada visible: tamaños de búfer, textos de registro,
límites que otra comprobación ya cubre.

## 8. Cómo repetirlo

```bash
dotnet build tests/MonshouNoMusic.Fuzz -c Release

# Diferenciales. Necesitan flac, ffmpeg, lame, vorbis-tools y python3 con numpy y mutagen.
python3 tests/Differential/differential.py decode --count 300 --seed 2     # o read, write
python3 tests/Differential/make_tag_matrix.py tests/Fixtures/TagMatrix     # regenera la matriz de etiquetas

# Grabar la app. --pulse usa el servidor PulseAudio en marcha; sin él, el audio simulado de Godot.
dotnet build && godot --headless --path . --import
python3 tests/Differential/playback.py /ruta/a/godot --pulse

# Fuzzing de C# (afl++ y `dotnet tool install SharpFuzz.CommandLine`)
cp -r tests/MonshouNoMusic.Fuzz/bin/Release/net10.0 /tmp/fuzz
for d in Core Utils Storage Metadata FuzzTargets; do sharpfuzz /tmp/fuzz/MonshouNoMusic.$d.dll; done
AFL_SKIP_BIN_CHECK=1 afl-fuzz -t 5000 -m none -i semillas -o salida -- dotnet /tmp/fuzz/MonshouNoMusic.Fuzz.dll fuzz flac
dotnet /tmp/fuzz/MonshouNoMusic.Fuzz.dll replay flac salida/default/crashes/id*

# Código nativo con ASan y UBSan (afl++, clang, ANDROID_NDK_HOME y JAVA_HOME)
android-plugin/tests-native/fuzz.sh /tmp/nativo 1500
SANITIZE=address,undefined android-plugin/tests-native/run.sh

# Mutación (`dotnet tool install dotnet-stryker`), desde tests/MonshouNoMusic.Tests
dotnet stryker --project MonshouNoMusic.Metadata.csproj --test-case-filter 'FullyQualifiedName~Tests.Metadata'
```

La integración continua repite en cada subida una versión corta de las diferenciales, la grabación y los sanitizadores. El
fuzzing y la mutación tardan demasiado y se lanzan a mano. Stryker necesita que la capa sea un proyecto propio: el
decodificador FLAC, que está en el proyecto de Godot, se midió en una copia con un proyecto temporal.
