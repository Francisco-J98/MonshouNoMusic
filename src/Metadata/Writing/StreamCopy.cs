using System;
using System.Buffers;
using System.IO;
using System.Threading;

namespace MonshouNoMusic.Metadata.Writing;

/// <summary>Copia de bloques de audio con buffer alquilado y cancelación cooperativa.</summary>
internal static class StreamCopy
{
    private const int BufferSize = 256 * 1024;

    /// <summary>Copia exactamente <paramref name="count"/> bytes (o hasta EOF si es negativo). Devuelve los bytes copiados.</summary>
    public static long Copy(Stream source, Stream destination, long count, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long copied = 0;
            while (count < 0 || copied < count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int want = count < 0 ? buffer.Length : (int)Math.Min(buffer.Length, count - copied);
                int read = source.Read(buffer, 0, want);
                if (read <= 0)
                {
                    break;
                }

                destination.Write(buffer, 0, read);
                copied += read;
            }

            return copied;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Longitud total de las etiquetas ID3v2 consecutivas al inicio (algunos ficheros tienen varias).</summary>
    public static long SkipLeadingId3v2(Stream stream)
    {
        long start = stream.Position;
        Span<byte> header = stackalloc byte[10];
        long position = start;
        for (int i = 0; i < 8; i++)
        {
            stream.Position = position;
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length ||
                !Utils.IO.AudioFormatSniffer.TryGetId3v2Length(header, out int total) ||
                position + total > stream.Length)
            {
                break;
            }

            position += total;
        }

        stream.Position = position;
        return position - start;
    }
}
