using System;
using System.Buffers;
using System.IO;
using Godot;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.Audio.Decoding;

/// <summary>
/// Crea <see cref="AudioStream"/> nativos de Godot (MP3, Ogg Vorbis, WAV) a partir de un fichero
/// del sistema. El fichero se lee con .NET (errores mapeados a <see cref="ErrorCode"/>, rutas de
/// cualquier volumen) y se pasa a <c>LoadFromBuffer(ReadOnlySpan&lt;byte&gt;)</c> usando un buffer
/// alquilado: no se crean arrays gestionados por pista. Seguro desde hilos de fondo.
/// </summary>
public static class NativeStreamFactory
{
    /// <summary>Tamaño máximo aceptado (protege la RAM frente a ficheros anómalos).</summary>
    public const long MaxFileBytes = 512L * 1024 * 1024;

    public static Result<AudioStream> Load(string path, AudioFormat format)
    {
        if (format is not (AudioFormat.Mp3 or AudioFormat.OggVorbis or AudioFormat.Wav))
        {
            return Result<AudioStream>.Fail(ErrorCode.UnsupportedFormat, path);
        }

        byte[]? rented = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            long length = fs.Length;
            if (length < SafeFileProbe.MinimumAudioFileLength)
            {
                return Result<AudioStream>.Fail(ErrorCode.TruncatedFile, path);
            }

            if (length > MaxFileBytes)
            {
                return Result<AudioStream>.Fail(ErrorCode.NotSupported, "Fichero demasiado grande.");
            }

            rented = ArrayPool<byte>.Shared.Rent((int)length);
            int read = fs.ReadAtLeast(rented.AsSpan(0, (int)length), (int)length, throwOnEndOfStream: false);
            ReadOnlySpan<byte> data = rented.AsSpan(0, read);

            AudioStream? stream = format switch
            {
                AudioFormat.Mp3 => AudioStreamMP3.LoadFromBuffer(data),
                AudioFormat.OggVorbis => AudioStreamOggVorbis.LoadFromBuffer(data),
                AudioFormat.Wav => AudioStreamWav.LoadFromBuffer(data, new Godot.Collections.Dictionary()),
                _ => null,
            };

            if (stream is null || stream.GetLength() <= 0)
            {
                return Result<AudioStream>.Fail(ErrorCode.CorruptFile, path);
            }

            return Result<AudioStream>.Ok(stream);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return Result<AudioStream>.Fail(AtomicFile.MapException(ex), ex.Message);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }
}
