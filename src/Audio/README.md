# src/Audio — Pipeline de audio

- `Engine/`: `AudioEngine` (hilo de bombeo propio, gapless, crossfade, fundidos, ReplayGain),
  `Voice`, `EngineCommand`, `PlaybackQueue` y `PlaybackController` (`IPlaybackController`: cola + motor + sesión del
  sistema, temporizador de apagado y pistas largas).
- `Decoding/`: FLAC en C# puro (`Flac/`), `ManagedSource` (RingBuffer), `DecodeWorker`,
  `LinearResampler`, `StereoMapper`, `NativeStreamFactory` (MP3/Ogg/WAV nativos).
- `Output/`: `AudioOutputGraph` (bus Music: preamp → EQ10 → limitador → espectro → corrección de tono; reproductor
  polifónico + un `AudioStreamGenerator` por frecuencia) y `ManagedOutputChannel`.
  Implementa `IPlaybackSpeedControl` (0,5× a 2×).
- `Dsp/`: `GodotEqualizer` (`AudioEffectEQ10`; los preajustes están en `Core/Domain/EqualizerPresets`) y `SpectrumProvider` (FFT Zero-GC).

Dependencias permitidas: `Core`, `Utils`, `Godot` (lo vigila `LayerTests`). Detalle: `docs/FASE_2_AUDIO_Y_PLATFORM.md` §3.
