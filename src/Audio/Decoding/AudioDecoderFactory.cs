using MonshouNoMusic.Audio.Decoding.Flac;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Audio.Decoding;

/// <summary>Decodificadores gestionados disponibles (formatos sin stream nativo en Godot).</summary>
public sealed class AudioDecoderFactory : IAudioDecoderFactory
{
    public bool Supports(AudioFormat format) => format == AudioFormat.Flac;

    public IAudioDecoder? Create(AudioFormat format) => format switch
    {
        AudioFormat.Flac => new FlacDecoder(),
        _ => null,
    };
}
