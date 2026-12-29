using System;
using System.Buffers.Binary;
using System.IO;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Utils.IO;

namespace MonshouNoMusic.UI.Data;

/// <summary>Última sesión de reproducción (cola, posición y modos) para "Reanudar al abrir".</summary>
public sealed record PlaybackSession(TrackId[] Queue, int Index, double PositionSeconds, RepeatMode Repeat, ShuffleMode Shuffle);

/// <summary>
/// Persistencia binaria compacta de la sesión (<c>session.bin</c>): cabecera mágica + versión, ids de la
/// cola, índice, posición y modos. Escritura atómica (temp + replace) y lectura defensiva: un archivo
/// truncado o corrupto se ignora sin excepciones.
/// </summary>
public static class SessionStore
{
    private const uint Magic = 0x4D4E4D53; // "SMNM"
    private const int Version = 1;
    private const int MaxTracks = 200_000;
    private const int HeaderSize = 4 + 4 + 4 + 4 + 8 + 1 + 1;

    public static string PathIn(string dataDirectory) => Path.Join(dataDirectory, "session.bin");

    public static Result Save(string path, PlaybackSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        int count = Math.Min(session.Queue.Length, MaxTracks);
        var buffer = new byte[HeaderSize + (count * 8)];
        Span<byte> span = buffer;
        BinaryPrimitives.WriteUInt32LittleEndian(span, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], Version);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], count);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], session.Index);
        BinaryPrimitives.WriteDoubleLittleEndian(span[16..], double.IsFinite(session.PositionSeconds) ? session.PositionSeconds : 0);
        span[24] = (byte)session.Repeat;
        span[25] = (byte)session.Shuffle;
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(span[(HeaderSize + (i * 8))..], session.Queue[i].Value);
        }

        return AtomicFile.WriteAllBytes(path, buffer);
    }

    public static PlaybackSession? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] data = File.ReadAllBytes(path);
            return Parse(data);
        }
        catch (Exception ex) when (AtomicFile.IsIoException(ex))
        {
            return null;
        }
    }

    /// <summary>Parseo defensivo (testeable).</summary>
    public static PlaybackSession? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic ||
            BinaryPrimitives.ReadInt32LittleEndian(data[4..]) != Version)
        {
            return null;
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (count < 0 || count > MaxTracks || data.Length < HeaderSize + ((long)count * 8))
        {
            return null;
        }

        int index = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        double position = BinaryPrimitives.ReadDoubleLittleEndian(data[16..]);
        byte repeat = data[24];
        byte shuffle = data[25];
        var ids = new TrackId[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = new TrackId(BinaryPrimitives.ReadInt64LittleEndian(data[(HeaderSize + (i * 8))..]));
        }

        return new PlaybackSession(
            ids,
            count == 0 ? -1 : Math.Clamp(index, 0, count - 1),
            double.IsFinite(position) && position > 0 ? position : 0,
            repeat <= (byte)RepeatMode.One ? (RepeatMode)repeat : RepeatMode.Off,
            shuffle <= (byte)ShuffleMode.On ? (ShuffleMode)shuffle : ShuffleMode.Off);
    }
}
