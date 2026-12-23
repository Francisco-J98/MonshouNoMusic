# src/Metadata — Tags, carátulas y letras

- `Reading/`: `BasicMetadataReader` (FLAC, Ogg Vorbis, WAV, MP3; tags, propiedades, ReplayGain, carátulas).
- `Writing/`: `TagFileRewriter` (`IMetadataWriter`): escritura atómica con verificación; escritores
  FLAC, Ogg Vorbis, ID3v2.4/MP3 y WAV; `OverwriteJournal` para Scoped Storage.
- `Editing/`: `MetadataEditService` (`IMetadataEditor`): validación, BD, eventos, edición por lotes.
- `Lyrics/`: `LrcFormat` + `LrcLyricsProvider` (`ILyricsProvider`).
- `Artwork/`: `ArtworkEditor` (recortador), `ArtworkCropMath`, `ArtworkTextureCache`
  (`IArtworkCache<ImageTexture>`, LRU en memoria y disco, los dos con tope) y `LibraryArtworkSource`.

Dependencias permitidas: `Core`, `Utils`, `Godot` (solo en `Artwork/` para `Image`/`ImageTexture`).
Detalle: `docs/FASE_3_METADATOS_Y_PLAYLISTS.md`.
