# src/Platform — Abstracciones e integración nativa

- `Abstractions/`: detección de plataforma y contrato de nombres del plugin Android (sin Godot).
- `GodotEngine/`: implementaciones sobre APIs de Godot (rutas, logs, dispatcher de hilo principal).
  `Artwork/`: `ArtworkEditor` (recortador) y `ArtworkTextureCache` (`IArtworkCache<ImageTexture>`, LRU en memoria y
  disco, los dos con tope).
- `Android/`: puente C# ↔ plugin Kotlin v2 (`android-plugin/`): sesión multimedia, permisos,
  Android Auto, MediaStore, volúmenes y carga de `libe_sqlite3.so`. Las llamadas al plugin que no salen del hilo principal
  pasan por `AndroidJniThread`.
- `Desktop/`: teclas multimedia (Windows `RegisterHotKey`, Linux MPRIS), bandeja
  (`StatusIndicator`), papelera, volúmenes.

El namespace es `MonshouNoMusic.Platform.GodotEngine` (y no `.Godot`) para no ocultar el namespace
global `Godot` dentro del proyecto.

Dependencias permitidas: `Core`, `Utils`, `Metadata`, `Godot` (lo vigila `LayerTests`).

Detalle: `docs/FASE_2_AUDIO_Y_PLATFORM.md` §5–7.
