# Cambios por versión

Resumen para leer de un vistazo. El detalle técnico, con causas y pruebas, está en
[`docs/FASE_5_PRODUCCION.md`](docs/FASE_5_PRODUCCION.md) §4.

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
