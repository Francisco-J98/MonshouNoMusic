# src/Storage — Biblioteca, SQLite, ficheros y playlists

- `Database/`: `SqliteLibraryRepository` (WAL, índices, FTS5, paginación sin asignar listas).
  Esquema v2: historial de escucha y posición de pistas largas.
- `Scanning/`: `LibraryScanner` (enumerador → `Channel<T>` → lectores → escritor por lotes).
- `Files/`: `FileOperationService` (borrar/mover/renombrar seguros; la operación física la hace el
  `IPlatformFileGateway` de cada plataforma).
- `Playlists/`: `SqlitePlaylistRepository` (manuales e inteligentes), `SmartPlaylistQuery` (reglas →
  SQL parametrizado) y `M3u8PlaylistInterop` (.m3u8/.m3u).
- `Settings/`: `JsonSettingsStore` (escritura atómica, tolerante a corrupción).

Proyecto `MonshouNoMusic.Storage`, el único que usa `Microsoft.Data.Sqlite`. Dependencias permitidas: `Core`, `Utils`
(`docs/ARQUITECTURA_CAPAS.md`). Detalle: `docs/FASE_2_AUDIO_Y_PLATFORM.md` §4–5 y
`docs/FASE_3_METADATOS_Y_PLAYLISTS.md` §6.
