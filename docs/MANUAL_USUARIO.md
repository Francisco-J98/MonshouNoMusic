# Monshou No Music — Manual de usuario

**Versión 1.1.5.** Los nombres entre «comillas» son los que aparecen en la app. Las capturas usan una biblioteca de
demostración con artistas y discos inventados.

1. [Primeros pasos](#1-primeros-pasos)
2. [Biblioteca](#2-biblioteca)
3. [Reproductor](#3-reproductor)
4. [Cola y playlists](#4-cola-y-playlists)
5. [Letra, visualizador y ecualizador](#5-letra-visualizador-y-ecualizador)
6. [Editar, renombrar, mover y eliminar canciones](#6-editar-renombrar-mover-y-eliminar-canciones)
7. [Estadísticas de escucha](#7-estadísticas-de-escucha)
8. [Aspecto y rotación](#8-aspecto-y-rotación)
9. [Modo coche y Android Auto](#9-modo-coche-y-android-auto)
10. [Escritorio](#10-escritorio)
11. [Problemas frecuentes](#11-problemas-frecuentes)

---

## 1. Primeros pasos

### Android

1. Instala el APK (Android 7 o superior, 64 bits).
2. Al abrir la app, concede el permiso **«Música y audio»**. En Android 12 y anteriores se llama «Almacenamiento».
   La app no pide acceso a todos los archivos ni a Internet.
3. La app busca sola las carpetas con música en la memoria interna, la tarjeta SD y el USB. La primera vez puede tardar
   si tienes miles de canciones.

### Windows, Linux y macOS

La app añade tu carpeta de Música. Para añadir otras, arrástralas a la ventana o usa *Ajustes → Carpetas de música*.

### Añadir o quitar carpetas

![Carpetas de música](capturas/movil_ajustes_carpetas.png)

En *Ajustes → Carpetas de música*:

| Botón | Qué hace |
|---|---|
| «Añadir carpeta» | Elige una carpeta. En el móvil pregunta antes si está en la memoria interna, la SD o un USB |
| «Buscar música» | Encuentra y añade las carpetas con música que falten |
| «Reescanear» | Busca canciones nuevas, cambiadas o borradas |
| «Reescaneo completo» | Vuelve a leer las etiquetas de todos los archivos. Tarda más |
| «Detener escaneo» | Cancela el escaneo en curso |
| Interruptor de cada carpeta | La incluye o la excluye de la biblioteca |
| Papelera | Quita la carpeta de la biblioteca. **No borra los archivos** |

Formatos compatibles: **MP3, Ogg Vorbis (`.ogg`), WAV y FLAC**. Los `.m4a`/AAC, `.opus` y `.wma` se ignoran. Una carpeta
con un archivo `.nomedia` también.

---

## 2. Biblioteca

| Canciones | Álbumes | Carpetas |
|:---:|:---:|:---:|
| ![Canciones](capturas/movil_biblioteca_canciones.png) | ![Álbumes](capturas/movil_biblioteca_albumes.png) | ![Carpetas](capturas/movil_biblioteca_carpetas.png) |

- **Pestañas:** «Canciones», «Álbumes», «Artistas», «Géneros», «Favoritas» y «Carpetas».
- **Buscar:** escribe en el cuadro superior. Busca por el principio de cada palabra, sin importar tildes ni mayúsculas.
- **Ordenar** (icono de líneas): título, artista, álbum, añadidas recientemente, más reproducidas, reproducidas
  recientemente, duración o año.
- **Aleatorio** (icono de flechas cruzadas): reproduce toda la lista mezclada.
- **Tocar una canción** la reproduce y pone el resto de la lista en la cola.
- **Tocar un álbum, artista, género o carpeta** abre sus canciones, con botones para reproducir, mezclar y añadir a la
  cola.

### Menú de una canción

Toca los tres puntos o mantén pulsada la canción (clic derecho en escritorio).

![Menú de canción](capturas/movil_menu_cancion.png)

Desde aquí puedes añadirla a la cola o a una playlist, ir al álbum o al artista, marcarla como favorita, editar sus
etiquetas y carátula, y renombrar, mover o eliminar el archivo.

---

## 3. Reproductor

Toca la barra inferior, o desliza hacia arriba sobre ella, para abrir el reproductor completo.

| Reproductor | Temporizador | Velocidad |
|:---:|:---:|:---:|
| ![Reproductor](capturas/movil_reproductor_temporizador_velocidad.png) | ![Temporizador](capturas/movil_temporizador.png) | ![Velocidad](capturas/movil_velocidad.png) |

### Gestos

| Gesto | Resultado |
|---|---|
| Deslizar la carátula a la izquierda | Canción siguiente |
| Deslizar la carátula a la derecha | Canción anterior |
| Doble toque en la carátula | Marcar o quitar de favoritas |
| Deslizar hacia abajo | Cerrar el reproductor |

«Anterior» vuelve al principio de la canción si ya han sonado más de 3 segundos. La fila de iconos bajo los controles
abre la letra, la cola, el visualizador, el ecualizador y el modo coche.

### Temporizador de apagado

Botón «Temporizador». Elige entre 5 minutos y 2 horas, o «Al terminar esta canción». El botón muestra el tiempo que
queda; en los últimos 6 segundos el volumen baja y la música se pausa. Para cancelarlo, tócalo otra vez y elige
«Desactivar temporizador».

### Velocidad

Botón «Velocidad». Siete pasos de 0,5× a 2×. En *Ajustes → Reproducción*:

- **«Mantener el tono»** evita que las voces suenen más agudas o graves. En música puede añadir un matiz metálico;
  desactívalo si te molesta.
- **«Retomar pistas largas»** recuerda por dónde ibas en las pistas de 10 minutos o más, como audiolibros y sesiones.

### Ajustes de sonido

![Ajustes de reproducción](capturas/movil_ajustes_reproduccion.png)

| Ajuste | Qué hace |
|---|---|
| «Reproducción sin pausas (gapless)» | Encadena las canciones sin silencio |
| «Fundido cruzado» | Mezcla el final de una canción con el principio de la siguiente, hasta 12 s. «No» lo desactiva |
| «ReplayGain» | Iguala el volumen entre canciones si los archivos traen esa etiqueta: por pista, por álbum o «Inteligente» (el del álbum si existe y, si no, el de la pista) |
| «Evitar saturación» | Limita la subida de volumen para que no distorsione |
| «Reanudar al abrir» | Recupera la cola y la posición de la última vez |

---

## 4. Cola y playlists

| Cola | Playlists | Playlist inteligente | Importar |
|:---:|:---:|:---:|:---:|
| ![Cola](capturas/movil_cola.png) | ![Playlists](capturas/movil_playlists.png) | ![Playlist inteligente](capturas/movil_playlist_inteligente.png) | ![Importar](capturas/movil_importar_m3u8.png) |

**Cola.** Toca una canción para saltar a ella. En su menú puedes subirla, bajarla o quitarla. «Ir a la actual» te lleva a
la que suena y «Vaciar» borra la cola.

**Playlist normal.** «Nueva» en Playlists y, después, «Añadir a playlist…» en el menú de cualquier canción.

**Playlist inteligente.** Se llena sola con las canciones que cumplen unas reglas y se actualiza siempre. Toca
«Inteligente» y parte de una plantilla: «Añadidas recientemente», «Más escuchadas», «Escuchadas esta semana», «Nunca
escuchadas» o «Alta calidad (FLAC)». Puedes combinar reglas, elegir el orden y limitar el número de canciones.

**Importar y exportar `.m3u8`.** «Importar .m3u8» crea una playlist con las canciones de la lista que ya estén en tu
biblioteca; las busca por ruta y, si no, por nombre de archivo. Para exportar, abre la playlist y elige «Exportar a
.m3u8…» en su menú. Ahí también están «Renombrar…», «Editar reglas…» y «Eliminar playlist». Eliminar una playlist no
borra canciones.

---

## 5. Letra, visualizador y ecualizador

| Letra | Visualizador | Ecualizador |
|:---:|:---:|:---:|
| ![Letra](capturas/movil_letra.png) | ![Visualizador](capturas/movil_visualizador.png) | ![Ecualizador](capturas/movil_ecualizador.png) |

- **Letra.** La app usa el archivo `.lrc` con el mismo nombre que la canción o la letra incrustada en ella. Si tiene
  tiempos, la línea actual se resalta y puedes tocar otra para saltar a ese momento. «Editar» permite escribirla o
  pegarla.
- **Visualizador.** «Barras», «Espejo» u «Onda», a 60 o 120 FPS.
- **Ecualizador.** Actívalo con el interruptor y elige un preajuste (graves, agudos, voz, rock, electrónica, clásica o
  loudness) o mueve las 10 bandas, de −12 a +12 dB. «Restablecer» lo deja plano. Si subes mucho las bandas, baja
  «Preamp» para que no sature.

---

## 6. Editar, renombrar, mover y eliminar canciones

![Editor de etiquetas](capturas/movil_editor_etiquetas.png)

En el menú de la canción:

- **«Editar etiquetas y carátula»**: título, artista, álbum, género, año, números de pista y disco, comentario y letra.
  La carátula se puede cambiar, encuadrar, girar, voltear o quitar. Los cambios se guardan **dentro del archivo**. Antes
  de sustituirlo, la app comprueba que el resultado es correcto; si algo falla, el original queda como estaba.
- **«Renombrar archivo…»** y **«Mover a carpeta…»**: nunca sobrescriben otro archivo.
- **«Eliminar archivo»**: en escritorio va a la papelera. **En Android es definitivo.** La app pide confirmación salvo
  que la desactives en *Ajustes → Archivos*.

En Android 11 o superior, el sistema muestra su propio aviso cuando el archivo lo creó otra app. Acéptalo para
continuar. Android solo permite mover música dentro del mismo almacenamiento y a carpetas estándar como `Music` o
`Download`. Un FLAC que está sonando puede no dejarse editar: pausa o cambia de canción.

---

## 7. Estadísticas de escucha

*Ajustes → Reproducción → «Estadísticas de escucha…»*

![Estadísticas](capturas/movil_estadisticas.png)

Muestra reproducciones, tiempo de escucha y las 10 canciones, artistas y álbumes más escuchados en 7 días, 30 días,
12 meses o todo. Toca una canción para reproducirla, o un artista o álbum para abrirlo.

- El tiempo es aproximado: cada reproducción cuenta la duración completa.
- El historial por periodos empieza con la 1.1.0. De versiones anteriores solo se conserva la última escucha de cada
  canción; «Todo» sí incluye los contadores antiguos.
- Los datos no salen del dispositivo.

---

## 8. Aspecto y rotación

| Ajustes | Pizarra | Claro | Estelar |
|:---:|:---:|:---:|:---:|
| ![Apariencia](capturas/movil_ajustes_apariencia.png) | ![Pizarra](capturas/movil_tema_pizarra.png) | ![Claro](capturas/movil_tema_claro.png) | ![Estelar](capturas/movil_tema_estelar.png) |

- **Tema:** «AMOLED» (negro puro, ahorra batería en pantallas OLED), «Pizarra», «Claro», «Estelar» y «Sistema», que
  alterna entre AMOLED y Claro según el modo oscuro del dispositivo.
- **Color de acento:** ocho colores o uno personalizado.
- **«Acento desde la carátula»:** usa el color del disco que suena. Viene desactivado.
- **Pantalla y rotación:** «Automática», «Vertical», «Horizontal» o «Coche».

![Acento desde la carátula](capturas/movil_reproductor_acento_caratula.png)

En horizontal, la navegación pasa a un lateral:

![Biblioteca en apaisado](capturas/movil_apaisado_biblioteca.png)

![Reproductor en apaisado](capturas/movil_apaisado_reproductor.png)

---

## 9. Modo coche y Android Auto

### Modo coche

![Modo coche](capturas/movil_modo_coche.png)

Pantalla con botones grandes, reloj y la siguiente canción. Se abre con el icono del coche en el reproductor o en
*Ajustes → Pantalla y rotación → «Coche»*, y se cierra con la ✕ o con Atrás. Desliza en cualquier parte para cambiar de
canción y toca para pausar. La pantalla no se apaga mientras está abierto. También funciona con el teléfono en vertical.

### Android Auto

> Todavía no se ha probado en un coche real ni en el simulador.

1. En el teléfono, abre los ajustes de Android Auto, pulsa 10 veces sobre «Versión» y, en los ajustes de desarrollador,
   activa **«Fuentes desconocidas»**. Hace falta porque el APK no viene de Google Play.
2. Abre Monshou No Music en el teléfono antes de conectar. Puede quedarse en segundo plano, pero no cerrada.
3. En la pantalla del coche verás: todo en aleatorio, cola, playlists, álbumes, artistas, favoritas y añadidas
   recientemente. También puedes pedir música por voz: «reproduce … en Monshou No Music».

Cada lista muestra como máximo 500 canciones, sin carátulas en la lista.

---

## 10. Escritorio

![Biblioteca en escritorio](capturas/escritorio_biblioteca.png)

A la derecha hay un panel con lo que suena, la cola y la letra. Abajo están los controles y el volumen.

| Tecla | Acción |
|---|---|
| `Espacio` | Reproducir o pausar |
| `Ctrl` + `→` / `←` | Siguiente / anterior |
| `Mayús` + `→` / `←` | Avanzar / retroceder 10 s |
| `Ctrl` + `L` | Ir a la Biblioteca |
| `F11` | Pantalla completa |
| `Esc` | Atrás |

| Sistema | Teclas multimedia | Bandeja |
|---|---|---|
| Windows | Siempre, también minimizada | Sí |
| Linux | Siempre, y en el panel de reproducción de GNOME o KDE | No |
| macOS | Solo con la ventana enfocada | Barra de menús |

---

## 11. Problemas frecuentes

| Problema | Qué hacer |
|---|---|
| No aparece mi música | Comprueba el permiso «Música y audio», pulsa «Buscar música» y luego «Reescanear». Mira que el formato sea compatible |
| La música se corta con la pantalla apagada | Ajustes de Android → Batería → sin restricciones para Monshou No Music |
| La música se para al usar Bluetooth, auriculares o un altavoz externo | Actualiza a la 1.1.2 o posterior, que se reconecta sola. Si se desconectan los auriculares, la pausa es normal: pulsa reproducir. Si vuelve a pasar, pulsa «Copiar diagnóstico» antes de cerrar la app |
| He sacado la tarjeta SD y faltan canciones | No se borran de la biblioteca: vuelven al insertar la tarjeta y reescanear |
| Un disco no muestra su carátula aunque hay un `cover.jpg` en la carpeta | Pulsa *Ajustes → Carpetas de música → «Reescaneo completo»*. Valen `cover`, `folder`, `front`, `album` y `albumart` en `.jpg`, `.png` o `.webp` |
| La letra se ve en vertical, letra a letra, o el modo coche se corta | Eran fallos de la 1.1.0. Actualiza a la 1.1.1 |
| Android no deja instalar la actualización | Si tienes la 1.0.6 o anterior, desinstálala primero. La biblioteca se vuelve a crear; tus archivos no se tocan |
| macOS dice que no puede verificar al desarrollador | Clic derecho sobre la app → Abrir |
| Quiero volver a la 1.0.9 | Hay que borrar los datos de la app: la biblioteca de la 1.1.0 no se abre en versiones anteriores |
| Otra cosa | *Ajustes → Carpetas de música → «Copiar diagnóstico»* y pega el texto en tu mensaje. Incluye la salida de audio y las últimas órdenes recibidas, y también rutas de tus carpetas: revísalo antes de publicarlo |
