# src/UI — Interfaz adaptativa

| Carpeta | Contenido |
|---|---|
| `Theming/` | `ThemeService` (Theme único, transición animada), `AppThemeResource` (presets `.tres`), paletas, `ColorMath` (WCAG/HSL), `DominantColorExtractor` (Zero-GC) |
| `Layout/` | `UiScale` (1 unidad = 1 dp), `SafeAreaContainer` (safe area, cutouts, teclado), `LayoutResolver`, `OrientationDecider` + `OrientationController` (sensores) |
| `Virtualization/` | `VirtualList` (pool fijo, fling cinético, rejilla) y `VirtualListMath` |
| `Gestures/` | `GestureMath` (clasificación pura) y `SwipeArea` |
| `Controls/` | Controles dibujados a mano (iconos vectoriales, sliders, interruptores, carátulas, espectro), diálogos, toasts, `TouchScrollContainer` (obligatorio en vez de `ScrollContainer`), fondo Estelar, `UiFactory`, `NodeLifetime` |
| `Navigation/` | `PageView` y `NavigationController` (secciones + pila de detalle) |
| `Shell/` | `MainShell` (escena principal), barras, `UiContext` (servicios), selector de archivos, mensajes |
| `Data/` | Fuentes de datos paginadas, filas, sesión y coordinador de ajustes |
| `Views/` | Todas las pantallas, más las estadísticas y los diálogos de temporizador y velocidad |
| `Diagnostics/` | Pruebas dentro del motor: audio, metadatos, interfaz y clics reales |

Las pantallas raíz tienen su escena en `scenes/Views/`. Reglas: la UI solo habla con las capas
inferiores mediante contratos de `Core` resueltos en `UiContext` (lo vigila `LayerTests`, ver
`docs/ARQUITECTURA_CAPAS.md`); nada de E/S en el hilo principal;
rutas por frame sin asignaciones. Detalle completo en `docs/FASE_4_UI_UX.md`.
