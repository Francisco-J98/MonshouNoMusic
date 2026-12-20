using System;

namespace MonshouNoMusic.Core.Domain;

/// <summary>
/// Metadatos editables de una pista (ID3v2 / Vorbis Comments / FLAC). Inmutable: las ediciones
/// producen una copia con <c>with</c>, lo que permite deshacer y comparar cambios.
/// </summary>
public sealed record TrackMetadata
{
    public static readonly TrackMetadata Empty = new();

    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string AlbumArtist { get; init; } = string.Empty;
    public string Album { get; init; } = string.Empty;
    public string Genre { get; init; } = string.Empty;
    public string Composer { get; init; } = string.Empty;
    public string Comment { get; init; } = string.Empty;

    /// <summary>Año (0 = desconocido).</summary>
    public int Year { get; init; }

    public int TrackNumber { get; init; }
    public int TrackTotal { get; init; }
    public int DiscNumber { get; init; }
    public int DiscTotal { get; init; }

    /// <summary>Letra sin sincronizar embebida (USLT / LYRICS). Las .lrc sincronizadas se gestionan aparte.</summary>
    public string Lyrics { get; init; } = string.Empty;

    /// <summary>Artista efectivo para agrupar álbumes.</summary>
    public string EffectiveAlbumArtist => string.IsNullOrWhiteSpace(AlbumArtist) ? Artist : AlbumArtist;

    /// <summary>Título a mostrar, usando el nombre de fichero si falta.</summary>
    public string DisplayTitle(string fileNameWithoutExtension) =>
        string.IsNullOrWhiteSpace(Title) ? fileNameWithoutExtension : Title;
}

/// <summary>Propiedades técnicas del flujo de audio.</summary>
public readonly record struct AudioProperties(
    AudioFormat Format,
    TimeSpan Duration,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    int BitrateKbps)
{
    public static readonly AudioProperties Unknown = new(AudioFormat.Unknown, TimeSpan.Zero, 0, 0, 0, 0);

    public bool IsLossless => Format is AudioFormat.Flac or AudioFormat.Wav;

    public DecoderBackend Backend => Format switch
    {
        AudioFormat.Mp3 or AudioFormat.OggVorbis or AudioFormat.Wav => DecoderBackend.NativeGodotStream,
        AudioFormat.Flac => DecoderBackend.ManagedStreaming,
        _ => DecoderBackend.None,
    };
}

/// <summary>
/// Valores ReplayGain 2.0. <see cref="float.NaN"/> indica ausencia del tag.
/// </summary>
public readonly record struct ReplayGainInfo(float TrackGainDb, float TrackPeak, float AlbumGainDb, float AlbumPeak)
{
    public static readonly ReplayGainInfo None = new(float.NaN, float.NaN, float.NaN, float.NaN);

    public bool HasTrackGain => !float.IsNaN(TrackGainDb);

    public bool HasAlbumGain => !float.IsNaN(AlbumGainDb);
}
