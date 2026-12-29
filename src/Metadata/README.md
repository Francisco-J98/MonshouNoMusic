# src/Metadata — Tags, carátulas y letras

- `Reading/`: `BasicMetadataReader` (FLAC, Ogg Vorbis, WAV, MP3; tags, propiedades, ReplayGain, carátulas).
- `Writing/`: `TagFileRewriter` (`IMetadataWriter`): escritura atómica con verificación; escritores
  FLAC, Ogg Vorbis, ID3v2.4/MP3 y WAV; `OverwriteJournal` para Scoped Storage.
- `Editing/`: `MetadataEditService` (`IMetadataEditor`): validación, BD, eventos, edición por lotes.
- `Lyrics/`: `LrcFormat` + `LrcLyricsProvider` (`ILyricsProvider`).
- `Artwork/`: `ArtworkCropMath` y `LibraryArtworkSource`. El recortador y la caché de texturas usan Godot y están en
  `src/Platform/GodotEngine/Artwork/`.

Proyecto `MonshouNoMusic.Metadata`. Dependencias permitidas: `Core`, `Utils`. Sin Godot: lo impide el compilador
(`docs/ARQUITECTURA_CAPAS.md`).
Detalle: `docs/FASE_3_METADATOS_Y_PLAYLISTS.md`.
