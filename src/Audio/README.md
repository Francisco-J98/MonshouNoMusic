# src/Audio — Pipeline de audio (Fase 2)

- `Engine/`: `AudioEngine` (hilo de bombeo propio, gapless, crossfade, fundidos, ReplayGain),
  `Voice`, `EngineCommand`, `PlaybackQueue` y `PlaybackController` (cola + motor + sesión del sistema).
- `Decoding/`: FLAC en C# puro (`Flac/`), `ManagedSource` (RingBuffer), `DecodeWorker`,
  `LinearResampler`, `StereoMapper`, `NativeStreamFactory` (MP3/Ogg/WAV nativos).
- `Output/`: `AudioOutputGraph` (bus Music: preamp → EQ10 → limitador → espectro; reproductor
  polifónico + un `AudioStreamGenerator` por frecuencia) y `ManagedOutputChannel`.
- `Dsp/`: `GodotEqualizer` (`AudioEffectEQ10` + presets) y `SpectrumProvider` (FFT Zero-GC).

Dependencias permitidas: `Core`, `Utils`, `Godot`. Detalle: `docs/FASE_2_AUDIO_Y_PLATFORM.md` §3.
