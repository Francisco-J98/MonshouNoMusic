# src/Core — Dominio y contratos

Proyecto `MonshouNoMusic.Core`. No depende de nada: ni de Godot, ni de otras capas, ni de paquetes.

- `Domain/`: entidades y valores (`Track`, `Playlist`, `AudioSettings`, `EqualizerPresets`, `CropRegion`…).
- `Contracts/`: interfaces de cada subsistema. Las pantallas solo conocen estas.
- `Events/`, `Services/`: canales de eventos sin asignaciones, `AppEventHub` y `ServiceRegistry`.
- `Primitives/`, `Logging/`, `Results/`: `RingBuffer`, pools, registro y `Result`.

Reglas y garantías: `docs/ARQUITECTURA_CAPAS.md`. Detalle: `docs/FASE_1_ARQUITECTURA.md`.
