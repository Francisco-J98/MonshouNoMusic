namespace MonshouNoMusic.Audio.Decoding.Flac;

/// <summary>Bloque STREAMINFO de FLAC.</summary>
public readonly record struct FlacStreamInfo(
    int MinBlockSize,
    int MaxBlockSize,
    int MinFrameSize,
    int MaxFrameSize,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    long TotalSamples);

/// <summary>Punto de la SEEKTABLE.</summary>
public readonly record struct FlacSeekPoint(long SampleNumber, long ByteOffset, int FrameSamples);
