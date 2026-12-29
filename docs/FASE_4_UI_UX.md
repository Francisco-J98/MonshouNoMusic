# Fase 4 — Interfaz adaptativa, temas y gestos

**Escrito para la 0.4.0 · revisado para la 1.1.1** · Godot 4.8 .NET · C# 14 / .NET 10 · renderer `gl_compatibility`

Esta fase convierte el motor de las fases 1–3 en una aplicación completa: shell adaptativo con cuatro
layouts, gestor de temas basado en `Resource` con color dominante de la carátula, lista virtualizada
Zero-GC, todas las vistas (biblioteca, reproductor, cola, letras, visualizador, ecualizador, playlists,
editor de metadatos/carátula, ajustes y gestor de carpetas), gestos táctiles, safe area/cutouts y
rotación inteligente por sensores.

### Estado en la 1.1.1

El diseño sigue vigente y el texto de abajo ya incluye las correcciones. Lo que más ha cambiado desde la 0.4.0:

| Versión | Cambio en la interfaz |
|---|---|
| 1.0.2 | `TouchScrollContainer`; la gravedad pasa a ser la señal principal de rotación; riel desplazable en apaisado |
| 1.0.3 | Barra inferior con 7 secciones a partir de 480 dp de ancho; los chips saltan de línea |
| 1.0.5 | Modo coche con reloj, tiempos y «A continuación» |
| 1.0.6 | Tema Estelar (`StarfieldBackground`), `TouchHoverReset`, plantillas de playlist inteligente; acento de la carátula desactivado por defecto |
| 1.0.8 | Carátulas redondeadas (`rounded_rect.gdshader`), resplandor (`AmbientGlow`) y píldoras (`RoundedPainter`) |
| 1.0.9 | Editor de playlist inteligente y selector de archivos adaptados a 360 dp |
| 1.1.0 | Pestaña Carpetas, `StatsView`, temporizador y velocidad (`PlaybackExtras`) |
| 1.1.1 | Corregidos la vista Letra, el modo coche en vertical y el panel derecho de escritorio |

No hay fallos de interfaz abiertos. Los de la 1.1.0: [`MANUAL_TECNICO.md` §12](MANUAL_TECNICO.md#12-fallos-de-la-110-corregidos-en-la-111). Todas las pantallas:
[`capturas/`](capturas/README.md).

| Vertical | Apaisado | Escritorio |
|:---:|:---:|:---:|
| ![Vertical](capturas/movil_biblioteca_albumes.png) | ![Apaisado](capturas/movil_apaisado_reproductor.png) | ![Escritorio](capturas/escritorio_biblioteca.png) |

---

## 1. Árbol de la fase

```
scenes/
  Main.tscn                     → MainShell (escena principal)
  Views/*.tscn                  → Library, Playlists, Queue, Lyrics, Visualizer, Equalizer, Settings
  Diagnostics/UiSmokeTest.tscn  → prueba de humo de la UI (nueva)
  Diagnostics/UiClickTest.tscn  → la app real manejada con clics y toques (1.0.1)
  Diagnostics/BootDiagnostics.tscn → antigua vista de arranque (Fase 1), ya no es la principal
themes/amoled.tres · slate.tres · light.tres   → AppThemeResource editables desde el inspector
src/UI/
  Theming/        ThemeService, AppThemeResource, ThemePalettes, ColorMath, DominantColorExtractor, ThemeNames
  Layout/         UiScale, SafeAreaContainer, LayoutResolver, OrientationDecider, OrientationController
  Virtualization/ VirtualList, VirtualListMath (+ KineticScroller)
  Gestures/       GestureMath, SwipeArea
  Controls/       IconPainter, IconButton, ValueSlider, ToggleSwitch, ArtworkView, SpectrumView,
                  ProgressLine, DialogHost, ToastHost, UiFactory, UiPalette/ThemedControl, NodeLifetime,
                  TouchScrollContainer, TouchHoverReset, StarfieldBackground, AmbientGlow, RoundedPainter
  Navigation/     PageView, NavigationController
  Shell/          MainShell, NavBar, TopBar, UiContext, FilePicker, UserMessages
  Data/           TrackListSource, TrackRow, GroupListSource, NowPlayingModel, SettingsCoordinator, SessionStore
  Views/          LibraryView, TrackListPage, PlaylistsView, SmartPlaylistEditorView, NowPlayingView,
                  MiniPlayer, TransportBar, CarModeView, QueueView, LyricsView, VisualizerView,
                  EqualizerView, SettingsView, MetadataEditorView, ArtworkCropper, PlayerBinding, TrackActions,
                  StatsView, PlaybackExtras
```

Cambios fuera de `src/UI` (mínimos y compatibles):

| Archivo | Cambio |
|---|---|
| `Core/Domain/LibraryGroup.cs` | Nuevo: `LibraryGroupKind` (Álbum/Artista/Género y, desde la 1.1.0, Carpeta) y `LibraryGroup.ToQuery()`. |
| `ILibraryRepository` / `SqliteLibraryRepository` | `GetGroupsAsync(kind, search, ct)`: `GROUP BY … COLLATE NOCASE`, álbumes por (álbum, artista), carátula representativa en la misma consulta, filtro FTS opcional. |
| `Audio/PlaybackController` | `PlayAt(queueIndex)` para tocar una entrada concreta de la cola. |
| `App/AppBootstrap` | `Task<bool> LibraryReady`: la UI espera a la base de datos sin bloquear el arranque. |
| `project.godot` | Escena principal = shell, `quit_on_go_back=false` (el botón atrás de Android lo gestiona la app), versión 0.4.0. |

---

## 2. Arquitectura de la UI

```
MainShell (Control, escena Main.tscn)
 ├─ UiScale (Node)                  1 unidad = 1 dp en cualquier pantalla
 ├─ Background (PanelContainer)
 └─ SafeArea (SafeAreaContainer)    márgenes de notch/cutouts/teclado
     ├─ Frame                       raíz del layout actual (se reconstruye al rotar)
     │    TopBar · PageHost · NavBar · MiniPlayer / TransportBar / panel lateral / CarModeView
     └─ Overlay                     reproductor a pantalla completa · toasts · diálogos
```

* **UiContext** resuelve una sola vez todos los servicios de las fases 1–3 (`ServiceRegistry`) y los
  expone a las vistas; ninguna vista busca servicios por su cuenta. Desde la 1.1.4 todos son contratos de `Core`
  ([capas §3](ARQUITECTURA_CAPAS.md#3-cómo-hablan-las-pantallas-con-el-resto)).
* **Nodos persistentes**: barra superior, navegación, mini-reproductor, barra de transporte, host de
  páginas y páginas raíz se crean una vez y solo se **re-parentan** al cambiar de layout. Rotar no
  pierde el scroll, la búsqueda ni el estado de las vistas.
* **Navegación**: `NavigationController` mantiene una página raíz por sección (creada perezosamente desde
  `scenes/Views/*.tscn`) y una pila para las páginas de detalle (álbum, artista, playlist, editor).
  El botón atrás (Android `GoBackRequested`, `Esc`, botón de la barra) cierra en orden: diálogo →
  reproductor completo → modo coche → página de detalle → sección Biblioteca → doble pulsación para salir.
* **Ciclo de vida**: las páginas se suscriben a eventos en `Build()` y se desuscriben en
  `NotificationPredelete`; los nodos creados como campos que nunca llegaron al árbol (p. ej. la barra de
  transporte en móvil) se liberan con `NodeLifetime.FreeDetached`. Resultado verificado: **0 objetos
  filtrados** al cerrar (`--verbose` de Godot).
* **Hilos**: todas las consultas SQLite se ejecutan en `Task.Run`; las continuaciones vuelven al hilo
  principal por el `SynchronizationContext` de Godot. La UI nunca bloquea en E/S.

### Escala y unidades

`UiScale` fija `ContentScaleMode = CanvasItems`, `Aspect = Expand` y recalcula `ContentScaleSize` como
`tamaño_ventana_px / densidad`, de modo que todo el layout se expresa en **dp**:

* Android: densidad = `IPlatformServices.DisplayScale` (densidad real del sistema).
* Desktop: `max(ScreenGetScale(), dpi/96 redondeado a 0,25)`, limitado a 0,75–4.
* Se recalcula con `SizeChanged` y `DpiChanged` (monitor distinto, cambio de escala del SO).

Los controles táctiles principales miden **≥ 48 dp** (`IconButton` 48–112 dp, filas de 64 dp,
interruptores y sliders con 48 dp de alto de toque).

---

## 3. Temas

### 3.1 Recursos

`AppThemeResource` (`[GlobalClass]`, `Resource`) define un preset: modo, fondo, superficie, variante,
texto, texto atenuado, divisor, acento por defecto, radio de esquinas y tamaño de fuente base.
Los tres presets (`themes/amoled.tres`, `slate.tres`, `light.tres`) se editan desde el inspector de
Godot sin tocar código; si falta o está corrupto, se usa la paleta compilada (`ThemePalettes`).

| Modo | Fondo | Superficie | Uso |
|---|---|---|---|
| AMOLED | `#000000` | `#0E0E10` | píxeles apagados en OLED (ahorro real) |
| Pizarra | `#121212` | `#1E1E1E` | oscuro Material |
| Claro | `#FAFAFA` | `#FFFFFF` | exteriores |
| Estelar (1.0.6) | `#05070F` | `#0C1122` | azul noche con estrellas estáticas. Paleta compilada, sin `.tres` |
| Sistema | AMOLED o Claro | según el tema | sigue `DisplayServer.IsDarkMode()` (se vuelve a evaluar al volver de segundo plano) |

### 3.2 `ThemeService`

* Construye **un único `Theme`** con variaciones de tipo (`TitleLabel`, `CaptionLabel`, `AccentButton`,
  `ChipButton`, `CardPanel`, `BarPanel`, `SheetPanel`, …) y ~35 `StyleBoxFlat` compartidos.
* Cambiar de modo o de acento **muta** esos StyleBox y colores con `SetBlockSignals(true)` y emite
  **un solo** `Theme.EmitChanged()`: no se crea ningún objeto por cambio de tema.
* Transición animada de 0,35 s (ease-out cúbico) interpolando la paleta completa.
* Los controles dibujados a mano heredan de `ThemedControl`, que compara `UiPalette.Revision` en cada
  frame (un entero) y redibuja solo cuando cambia.
* El tema se asigna al shell **y** a la ventana raíz: los popups (diálogos de archivo, menús) también lo
  reciben, y el shell funciona aunque se instancie bajo un `Node` que no sea `Control`.

### 3.3 Color dominante de la carátula (Zero-GC)

`DominantColorExtractor.Extract(ReadOnlySpan<byte> rgba, w, h)`:

1. Muestreo adaptativo (≤ 4 096 píxeles, paso uniforme), ignorando píxeles transparentes.
2. Histograma de **4 096 cubos** (RGB 4-4-4) en `stackalloc int[4096]` + sumas por canal.
3. Puntuación = `recuento × (0,25 + saturación) × penalización_luminosidad` (descarta negros, blancos y
   grises de fondo); presencia mínima del 0,5 %.
4. Segunda pasada: media real de los píxeles del cubo ganador (color fiel, no el centro del cubo).
5. `ColorMath.EnsureContrast` ajusta la luminosidad (manteniendo tono y saturación) hasta **≥ 3:1**
   sobre el fondo activo; el texto sobre el acento se elige con `OnColor` (WCAG).

Desde la 1.0.6 la opción «Acento desde la carátula» viene desactivada (clave `accentFromArtworkOptIn`). Desde la
1.1.1 se aplica en cuanto se activa.

`ThemeService` pide al caché LRU de la Fase 3 una miniatura de 64 px de la pista actual
(`ArtworkLoadedEvent`) y extrae el color sin bloquear. Medido: **0,11 ms y 0 bytes** por carátula
de 1024×1024.

---

## 4. Lista virtualizada Zero-GC

`VirtualList` (Control) + `IVirtualListDataSource<Control>` (contrato de la Fase 1):

* **Pool fijo**: solo se instancian `ceil(alto_vista / alto_fila) + 1 + 2·overscan` filas (15 en un
  móvil de 760 dp). La fila del índice `i` vive siempre en el hueco `i % pool`, así que al desplazarse
  solo se re-enlazan las filas que entran en pantalla (sin mover nodos en el árbol).
* **Modo rejilla** (`GridMinCellWidth`): portadas de álbum en columnas automáticas.
* **Scroll**: arrastre directo, fling cinético (`KineticScroller`: fricción exponencial independiente de
  los FPS, rebote elástico con muelle crítico), rueda, `PanGesture` de trackpad, teclado
  (flechas, Re/Av Pág, Inicio/Fin) y barra de desplazamiento.
* **Pulsación larga** (0,5 s) y clic derecho → menú contextual; doble toque/Enter → activar.
* `VirtualListMath.VisibleRange` acota en `double` antes de convertir a `int` (rebote, NaN o
  desplazamientos enormes muestran siempre la última página).
* **Datos paginados**: `TrackListSource` carga solo los **ids** de la consulta (array de `long`), y las
  pistas por páginas de 128 bajo demanda con LRU de 24 páginas; títulos/subtítulos se precalculan en
  segundo plano. Con 50 000 canciones la memoria de la lista es ~0,4 MB de ids + ≤ 3 072 pistas.
* `TrackRow` cachea por referencia el texto asignado a cada `Label`: re-enlazar la misma pista no toca
  el motor de texto.

**Medido en el motor** (`UiSmokeTest`, 200 000 filas reales `TrackRow`): pool de 15 filas que no
crece, 600 frames de fling continuo arriba/abajo con re-bind constante → **0 bytes gestionados
asignados en el hilo principal, contando toda la UI**. (El primer recorrido rellena la caché de
etiquetas de duración — 4,7 KB, una sola vez.)

---

## 5. Layouts adaptativos y rotación

### 5.1 Resolución del layout (`LayoutResolver`, puro)

| Condición (en dp) | Layout |
|---|---|
| Preferencia «Coche» | **Car**: carátula + título gigantes, botones de 88–112 dp, swipe para cambiar de pista |
| Alto ≥ ancho/1,05 | **Portrait**: barra superior, página, mini-reproductor, navegación inferior (4 secciones; 7 a partir de 480 dp de ancho) |
| Ancho ≥ 900 y (desktop o lado corto ≥ 600) | **DesktopMultiPanel**: barra lateral con 7 secciones, página central, panel derecho (Ahora / Cola / Letra) y barra de transporte con volumen |
| Resto (móvil apaisado) | **Landscape**: rail de iconos + página + mini-reproductor |

El reproductor completo (`NowPlayingView`) también se reorganiza: columna en vertical, carátula a la
izquierda y controles a la derecha en apaisado.

### 5.2 Rotación por sensores (Android)

`OrientationController` combina dos fuentes con `OrientationDecider` (puro, testeado):

1. **`Input.GetGravity()`** es la señal principal (eje dominante ≥ 1,35×; zona muerta diagonal). No decide nada con el
   teléfono plano (|z| ≥ 0,8 g) ni en aceleración brusca (módulo fuera de 0,6–1,4 g, p. ej. baches en el coche).
   Requiere `input_devices/sensors/enable_gravity=true` en `project.godot`.
2. **`DisplayServer.OrientationChanged`** (`DisplayServer.SensorOrientation`) solo se usa si no hay gravedad: en Android
   informa de la orientación de la pantalla, no de la física (1.0.2).
3. **Histéresis temporal** de 0,45 s: la orientación candidata debe mantenerse estable.

Preferencias (Ajustes → Pantalla y rotación): **Automática**, **Vertical** (bloquea con
`ScreenSetOrientation(Portrait)`), **Horizontal** (`SensorLandscape`) y **Coche** (horizontal forzado +
layout coche). En desktop la «rotación» es simplemente el tamaño de la ventana.

### 5.3 Safe area, cutouts y teclado

`SafeAreaContainer` (solo móvil por defecto) calcula márgenes a partir de:

* `DisplayServer.GetDisplaySafeArea()` (barras del sistema, esquinas redondeadas);
* `DisplayServer.GetDisplayCutouts()` — cada recorte se asigna al borde más cercano
  (`ApplyCutout`, puro), así un notch lateral en apaisado desplaza solo ese lado;
* `DisplayServer.VirtualKeyboardGetHeight()` mientras un `LineEdit`/`TextEdit` tiene el foco
  (el campo editado nunca queda bajo el teclado).

Todo se convierte de píxeles físicos a dp con la escala del canvas.

---

## 6. Gestos táctiles

`GestureMath.ClassifyRelease` (puro) + `SwipeArea` (Control):

| Gesto | Umbral | Dónde |
|---|---|---|
| Tap / doble tap | ≤ 10 dp, 0,3 s | filas, carátula (doble tap = favorito) |
| Pulsación larga | 0,5 s | filas → menú contextual |
| Swipe horizontal | ≥ 56 dp, o ≥ 28 dp a ≥ 380 dp/s (flick) | carátula: siguiente/anterior · mini-reproductor · modo coche |
| Swipe vertical | igual | reproductor completo: abajo = cerrar · mini-reproductor: arriba = abrir |
| Pinza / dos dedos | `InputEventMagnifyGesture` o dos `ScreenDrag` | recortador de carátula |

La carátula sigue al dedo con resistencia elástica (`Rubber`) y vuelve con animación si el gesto no
llega al umbral. Diagonales ambiguas se ignoran (relación 1,2:1).

---

## 7. Vistas

| Vista | Funciones |
|---|---|
| **Biblioteca** | Búsqueda FTS con debounce (250 ms), pestañas Canciones / Álbumes (rejilla) / Artistas / Géneros / Favoritas / Carpetas (1.1.0), orden (título, artista, álbum, añadidas, más reproducidas, reproducidas recientemente, duración, año), aleatorio total, progreso del escaneo, estado vacío con acceso a carpetas. |
| **Detalle** (álbum, artista, género, playlist) | Cabecera con carátula, Reproducir / Aleatorio / A la cola; en playlists: renombrar, editar reglas, exportar `.m3u8`, eliminar, quitar canciones. |
| **Menú de canción** | Reproducir a continuación, añadir a la cola, añadir a playlist, ir al álbum/artista, favorito, editar metadatos, renombrar archivo, mover, eliminar (con confirmación y permisos de Android). |
| **Reproductor completo** | Carátula con swipe, título/artista/álbum, seek, aleatorio/repetir, favorito, accesos a cola, letra, visualizador, ecualizador y modo coche; temporizador de apagado y velocidad (1.1.0); resplandor con el color de acento. |
| **Mini-reproductor / barra de transporte** | Progreso, play/siguiente; en desktop además anterior, aleatorio, repetir, favorito, seek y volumen. |
| **Cola** | Lista virtualizada, tocar = saltar, menú con subir/bajar/quitar/más opciones, vaciar, ir a la actual. |
| **Letra** | `.lrc` sincronizada con resaltado y auto-scroll, tocar una línea = saltar a ese tiempo, editor de texto LRC (se guarda con la escritura atómica de la Fase 3). |
| **Visualizador** | Barras / Espejo / Onda a 60 o 120 FPS (persistido), buffers preasignados (`SpectrumView`), Zero-GC. |
| **Ecualizador** | 10 sliders verticales bipolares ±12 dB, preamp, activar/desactivar, preajustes integrados (`EqualizerPresets`), restablecer; persistencia con debounce. Cabe en 360 dp de ancho y se desplaza en apaisado. |
| **Playlists** | Nueva, inteligente (editor de reglas: campo, operador, valor, coincidencia todas/alguna, orden, límite; 5 plantillas desde la 1.0.6), importar `.m3u8`. |
| **Estadísticas** (1.1.0) | Reproducciones, tiempo, canciones distintas y los 10 primeros en canciones, artistas y álbumes, por 7 días, 30 días, 12 meses o todo. |
| **Editor de metadatos y carátula** | Título, artista, artista del álbum, álbum, género, año, pista/total, disco/total, comentario, letra; carátula: cargar imagen, rotar, voltear, zoom/pan/pinza, restablecer, quitar; guarda con `IMetadataEditor` (atómico, Scoped Storage). |
| **Ajustes y carpetas** | Tema, 8 acentos + selector libre, acento desde carátula, orientación, gapless, crossfade, ReplayGain, evitar saturación, reanudar al abrir, velocidad, mantener el tono, retomar pistas largas, temporizador, confirmar borrado; carpetas vigiladas (añadir con diálogo nativo/SAF, activar, quitar, buscar música, reescanear, detener, copiar diagnóstico), volúmenes detectados, permisos, vaciar caché de carátulas, acerca de. |

Todos los mensajes de error de las capas inferiores (`ErrorCode`) se traducen en `UserMessages` y se
muestran como toast; ninguna excepción llega a la UI.

---

## 8. Escritorio

* Atajos: `Espacio` play/pausa · `Ctrl+←/→` anterior/siguiente · `Mayús+←/→` ±10 s · `Ctrl+L` biblioteca ·
  `F11` pantalla completa · `Esc` atrás (desactivados mientras se escribe en un campo).
* Arrastrar carpetas (o archivos: se usa su carpeta) sobre la ventana (`Window.FilesDropped`) las añade a la biblioteca y las escanea.
* Tamaño mínimo de ventana 360×480; diálogos de archivo nativos (`UseNativeDialog`).
* Sesión (cola, posición, modos) guardada en `session.bin` (binario con cabecera mágica y versión,
  escritura atómica, lectura defensiva) al pausar, al ir a segundo plano y al cerrar; «Reanudar al abrir».

---

## 9. Reglas Zero-GC aplicadas en la UI

| Ruta caliente | Técnica |
|---|---|
| Progreso/tiempos (cada frame) | `PlayerBinding.Update` compara valores y usa `DurationLabelCache` (cadenas precalculadas por segundo) |
| Scroll de listas | pool fijo, `slot = índice % pool`, caché de texto por referencia, sin LINQ ni cierres |
| Visualizador | `float[]` preasignados, `DrawColoredPolygon/DrawPolyline` con `ReadOnlySpan<Vector2>` |
| Iconos | `IconPainter` dibuja vectorialmente con `stackalloc` (sin texturas ni SVG en runtime) |
| Tema | mutación de StyleBox existentes + un `EmitChanged`; `ThemedControl` compara un entero |
| Color dominante | histograma `stackalloc`, sin arrays |
| Eventos | `AppEventHub` (structs `in`), sin delegados por frame; `NowPlayingModel.Version` por sondeo |
| StringName | todos los nombres de tema/acciones cacheados en `ThemeNames` / `UiActions` |

---

## 10. Verificación realizada

Tabla de la Fase 4 (0.4.0). En la 1.1.1: 245 pruebas xUnit, `UiSmokeTest` 33/33 y `UiClickTest` 123/123.

| Prueba | Resultado |
|---|---|
| `dotnet build` (Debug) y `-c ExportRelease` | 0 errores, 0 advertencias (analizadores .NET activos) |
| Pruebas lógicas (colores, contraste WCAG de las 3 paletas, color dominante, layouts, decisor de orientación con histéresis, gestos, matemáticas de la lista, KineticScroller, sesión binaria con 2 000 entradas aleatorias/truncadas, agrupaciones SQLite sobre 20 000 pistas) | **65/65 PASS**; agrupaciones: álbumes 34 ms, artistas+géneros 23 ms |
| `UiSmokeTest` en Godot (headless y con ventana): 4 layouts, 7 secciones, reproductor completo, 3 temas, re-enlace al volver a una sección, lista de 200 000 filas | **24/24 PASS**, 0 B asignados en 600 frames de scroll |
| Arranque y cierre de la app (`--verbose`) | 0 instancias ni RIDs filtrados |
| Regresión Fase 2 (`AudioSmokeTest`) y Fase 3 (`MetadataSmokeTest`) | OK |
| Revisión visual con capturas (Xvfb + OpenGL): vertical 412×892, apaisado 892×412, coche 892×412, escritorio 1280×800 en AMOLED/Pizarra/Claro | OK. `docs/capturas/` contiene ahora las de la 1.1.1 |

Errores encontrados y corregidos durante la verificación: barra de navegación que liberaba sus
elementos al rotar; vista de coche liberada al salir del layout; filas sin re-enlazar al volver a una
sección; ecualizador que no cabía en 360 dp; títulos de ajustes truncados; modo coche que no cabía en
un móvil apaisado; `VisibleRange` con desplazamientos fuera de rango.

Ejecutar las pruebas:

```bash
godot --headless --path . res://scenes/Diagnostics/UiSmokeTest.tscn   # código 0 = OK
godot --path . res://scenes/Diagnostics/UiSmokeTest.tscn              # además guarda capturas en user://captures
```

---

## 11. Límites conocidos

* Las capturas se generaron con llvmpipe; falta medir FPS y batería en dispositivos Android reales
  (gama baja y tablet) — parte del plan de QA de la Fase 5.
* Resuelto en la Fase 5: entrada táctil sintética en `UiSmokeTest`, `UiClickTest`, presets de exportación y firma.
* Corregido en la 1.1.1: [`MANUAL_TECNICO.md` §12](MANUAL_TECNICO.md#12-fallos-de-la-110-corregidos-en-la-111).
