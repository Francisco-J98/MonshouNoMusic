# Cambios por versión

Resumen para leer de un vistazo. El detalle técnico, con causas y pruebas, está en
[`docs/FASE_5_PRODUCCION.md`](docs/FASE_5_PRODUCCION.md) §4.

## 1.1.5 — 28 de diciembre de 2026

`versionCode 16`. Se instala encima de la 1.1.4 sin perder nada. Corrige lo que encontraron las pruebas diferenciales, el
fuzzing y la grabación de lo que suena.

- **Silencio entre canciones FLAC:** la app dejaba unos 75 ms entre dos FLAC seguidos, y ahora las une sin perder ni repetir
  una muestra. Afectaba a los discos en directo y a los mezclados.
- **Editar MP3 antiguos** (etiquetas de iTunes viejo, o dos etiquetas seguidas) ya no borra la carátula ni el ReplayGain.
- **FLAC de 32 bits en estéreo** sonaban con ruido, y un FLAC dañado podía dar un estallido.
- **Letras `.lrc`:** se ven líneas como `[Coro: todos]` y se entienden varias marcas de tiempo separadas por espacios.
- **Etiquetas:** en Ogg con varias imágenes se elige la portada. En FLAC con una etiqueta ID3 delante mandan las propias. Los
  WAV rellenados con ceros ya se pueden editar.
- **Pruebas:** de 279 a 712. [`docs/PRUEBAS_AVANZADAS.md`](docs/PRUEBAS_AVANZADAS.md) explica qué se ha visto funcionar de
  verdad y qué no.
- **Importar o exportar listas:** el diálogo ya cabe en un teléfono en vertical cuando la ruta de la memoria o de la tarjeta
  es larga.
- **Compilación:** funciona dentro de un repositorio Git con identificadores SHA-256, como el de GitHub, también con los SDK
  10.0.1xx.
- No se ha probado en un teléfono.

## 1.1.4 — 28 de diciembre de 2026

`versionCode 15`. Se instala encima de la 1.1.3 sin perder nada. Reorganiza el código por dentro: la app se ve y funciona igual.

- **Núcleo aislado de Godot:** `Core`, `Utils`, `Storage` y `Metadata` son ahora proyectos de C# propios. Usar Godot en
  ellos es un error de compilación.
- **Pantallas sin atajos:** el ecualizador, la letra, el editor de etiquetas, los ajustes y el temporizador usan los
  contratos de `Core` y ya no conocen las clases de audio, metadatos o plataforma.
- **14 pruebas nuevas:** 11 fallan si alguien se salta la separación y 3 cubren los preajustes del ecualizador.
- **Documentación:** [`docs/ARQUITECTURA_CAPAS.md`](docs/ARQUITECTURA_CAPAS.md) explica las reglas y dónde añadir lo nuevo.
- En un emulador de Android 14 se instala encima de la 1.1.3, arranca y conserva la biblioteca, pero
  iba tan lento que no se llegó a ver la interfaz. No se ha probado en un teléfono.

## 1.1.3 — 28 de diciembre de 2026

`versionCode 14`. Se instala encima de la 1.1.2 sin perder nada. Corrige los hallazgos de la auditoría de seguridad.

- **Editar etiquetas en Android:** si falla la escritura y también la restauración, la copia de la canción se conserva
  y la app lo vuelve a intentar al arrancar. Antes se borraba y la canción podía perderse.
- **APK sin modo depuración:** un ordenador con depuración USB autorizada ya no puede leer los datos de la app.
- **Archivos dañados o maliciosos:** carátulas, etiquetas, letras, FLAC y listas `.m3u8` tienen límites, para que no
  bloqueen la app ni agoten la memoria. Una carátula de más de 8192 px de lado o de 40 megapíxeles no se muestra, y una
  lista de más de 50 000 canciones no se importa.
- **Android Auto y otros navegadores multimedia:** además de estar en la lista, deben ser del sistema o venir de
  Google Play.
- En un emulador de Android 14 se instala encima de la 1.1.2 y abre con la misma biblioteca. No se ha probado
  en un teléfono.

## 1.1.2 — 28 de diciembre de 2026

`versionCode 13`. Se instala encima de la 1.1.1 sin perder nada.

- **Música parada con Bluetooth, auriculares o altavoz externo:** la app usa ahora una salida de audio propia que se
  reconecta sola las veces que haga falta. La canción espera en el mismo punto y sigue.
- **En pausa y entre canciones** la app conserva diez minutos el permiso de segundo plano, para que los botones del
  Bluetooth y de la notificación sigan respondiendo.
- **Llamadas:** si entra una mientras se carga una canción, ya no empieza a sonar encima, y sigue al colgar.
- **«Copiar diagnóstico»** incluye la salida de audio y quién pidió cada pausa.
- Comprobado con simulaciones y en un emulador de Android 14, no en un teléfono ni con Bluetooth real.

## 1.1.1 — 23 de diciembre de 2026

`versionCode 12`. Se instala encima de la 1.1.0 sin perder nada.

- **Letra:** el texto vuelve a leerse. Salía con una letra por renglón.
- **Modo coche:** ya no se corta con el teléfono en vertical.
- **Escritorio:** el panel derecho ya no se corta.
- **Carátulas de carpeta:** las canciones sin carátula propia muestran `cover.jpg`, `folder.jpg` o `front.jpg` de su
  carpeta. En una biblioteca ya creada hay que pulsar «Reescaneo completo» una vez.
- **«Acento desde la carátula»** se aplica al activarlo, sin esperar a la siguiente canción.

## 1.1.0 — 22 de diciembre de 2026

`versionCode 11`. La biblioteca pasa al esquema 2: se actualiza sola, pero después no se puede volver a la 1.0.9 sin
borrar los datos de la app.

- **Temporizador de apagado:** de 5 a 120 minutos bajando el volumen al final, o al terminar la canción.
- **Carpetas:** pestaña nueva en la Biblioteca.
- **Estadísticas de escucha** por 7 días, 30 días, 12 meses o todo.
- **Velocidad** de 0,5× a 2×, con opción de mantener el tono. Las pistas de 10 minutos o más se retoman donde quedaron.
- **Android Auto:** cola, playlists, álbumes, artistas, favoritas, recientes, aleatorio y búsqueda por voz. Sin probar
  en un coche ni en el simulador.

## 1.0.9 — 22 de diciembre de 2026

`versionCode 10`.

- El editor de playlist inteligente y el diálogo de importar `.m3u8` ya no se ven partidos en vertical.
- Los rótulos del selector de archivos en el móvil están en español.

## 1.0.8 — 22 de diciembre de 2026

`versionCode 9`.

- Corregido: sonaba una canción y la interfaz marcaba otra; la música se paraba sola entre canciones; un favorito recién
  marcado se desmarcaba; salir durante el arranque borraba la sesión.
- Menos batería: los hilos de audio duermen en pausa.
- Carátulas redondeadas, resplandor de color en el reproductor y tope para la caché de miniaturas.
- En Android, Atrás con música sonando deja la app en segundo plano en vez de cerrarla.

## 1.0.7 — 20 de diciembre de 2026

`versionCode 8`. Firma nueva: hay que desinstalar la 1.0.6 o anterior antes de instalarla.

- La app ya no se cierra al pulsar «Siguiente» muchas veces seguidas.
- La notificación y la canción que suena van sincronizadas al bloquear y desbloquear.
- El aviso de biblioteca vacía ya no se corta.

## 1.0.6 — 20 de diciembre de 2026

`versionCode 7`.

- Tema **Estelar**.
- «Acento desde la carátula» viene desactivado.
- Plantillas para las playlists inteligentes.
- Corregidas páginas que podían salir vacías, toques fantasma y el botón de pausa cortado en modo coche.

## 1.0.5 — 20 de diciembre de 2026

`versionCode 6`.

- Suena en segundo plano y se puede adelantar desde la notificación.
- Cambio de canción más suave, modo coche con reloj y «A continuación», e icono nuevo.

## 1.0.4 — 20 de diciembre de 2026

`versionCode 5`.

- Corregido el fallo que impedía abrir la biblioteca en Android (el APK llevaba la librería SQLite de Linux).
- La interfaz ya no se corta en vertical.

## 1.0.3 — 19 de diciembre de 2026

`versionCode 4`.

- «Buscar música» ya no se queda colgado y explica qué encuentra. Botones «Detener escaneo» y «Copiar diagnóstico».

## 1.0.2 — 19 de diciembre de 2026

- Android: rotación por sensores, desplazamiento con el dedo sobre botones, acceso a Ajustes en apaisado y detección de
  música en cualquier carpeta y en la SD.

## 1.0.1 — 19 de diciembre de 2026

- Corregido: los botones y los ajustes no hacían nada al abrir la app.

## 1.0.0 — 19 de diciembre de 2026

- Primera versión completa (fases 1 a 5): motor de audio, biblioteca, metadatos, playlists, interfaz, pruebas y
  exportación a cinco plataformas.
