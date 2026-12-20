# src/Platform — Abstracciones e integración nativa

- `Abstractions/`: detección de plataforma y contrato de nombres del plugin Android (sin Godot).
- `GodotEngine/`: implementaciones sobre APIs de Godot (rutas, logs, dispatcher de hilo principal).
- `Android/`: puente C# ↔ plugin Kotlin v2 (`android-plugin/`): sesión multimedia, permisos,
  MediaStore, volúmenes y carga de `libe_sqlite3.so`.
- `Desktop/`: teclas multimedia (Windows `RegisterHotKey`, Linux MPRIS), bandeja
  (`StatusIndicator`), papelera, volúmenes.

El namespace es `MonshouNoMusic.Platform.GodotEngine` (y no `.Godot`) para no ocultar el namespace
global `Godot` dentro del proyecto.
