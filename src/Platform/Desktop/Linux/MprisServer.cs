using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;
using Tmds.DBus.Protocol;

namespace MonshouNoMusic.Platform.Desktop.Linux;

/// <summary>
/// Servidor MPRIS 2 (D-Bus de sesión) para Linux: integra la app con las teclas multimedia del
/// entorno de escritorio (GNOME, KDE, XFCE… reenvían XF86AudioPlay/Next/Prev a MPRIS), applets de
/// sonido, <c>playerctl</c> y pantallas de bloqueo. Implementa <c>org.mpris.MediaPlayer2</c>,
/// <c>org.mpris.MediaPlayer2.Player</c> y <c>org.freedesktop.DBus.Properties</c>.
/// Los métodos llegan en hilos del pool; los comandos se entregan mediante <see cref="CommandReceived"/>.
/// </summary>
public sealed class MprisServer : IPathMethodHandler, IDisposable
{
    public const string ObjectPathValue = "/org/mpris/MediaPlayer2";
    private const string BusNameBase = "org.mpris.MediaPlayer2.monshounomusic";
    private const string RootInterface = "org.mpris.MediaPlayer2";
    private const string PlayerInterface = "org.mpris.MediaPlayer2.Player";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    private const string NoTrackPath = "/org/mpris/MediaPlayer2/TrackList/NoTrack";

    private static readonly ReadOnlyMemory<byte> s_rootXml = Encoding.UTF8.GetBytes("""
        <interface name="org.mpris.MediaPlayer2">
          <method name="Raise"/>
          <method name="Quit"/>
          <property name="CanQuit" type="b" access="read"/>
          <property name="CanRaise" type="b" access="read"/>
          <property name="HasTrackList" type="b" access="read"/>
          <property name="Identity" type="s" access="read"/>
          <property name="DesktopEntry" type="s" access="read"/>
          <property name="SupportedUriSchemes" type="as" access="read"/>
          <property name="SupportedMimeTypes" type="as" access="read"/>
        </interface>
        """);

    private static readonly ReadOnlyMemory<byte> s_playerXml = Encoding.UTF8.GetBytes("""
        <interface name="org.mpris.MediaPlayer2.Player">
          <method name="Next"/>
          <method name="Previous"/>
          <method name="Pause"/>
          <method name="PlayPause"/>
          <method name="Stop"/>
          <method name="Play"/>
          <method name="Seek"><arg direction="in" name="Offset" type="x"/></method>
          <method name="SetPosition"><arg direction="in" name="TrackId" type="o"/><arg direction="in" name="Position" type="x"/></method>
          <method name="OpenUri"><arg direction="in" name="Uri" type="s"/></method>
          <signal name="Seeked"><arg name="Position" type="x"/></signal>
          <property name="PlaybackStatus" type="s" access="read"/>
          <property name="Rate" type="d" access="readwrite"/>
          <property name="Metadata" type="a{sv}" access="read"/>
          <property name="Volume" type="d" access="readwrite"/>
          <property name="Position" type="x" access="read"/>
          <property name="MinimumRate" type="d" access="read"/>
          <property name="MaximumRate" type="d" access="read"/>
          <property name="CanGoNext" type="b" access="read"/>
          <property name="CanGoPrevious" type="b" access="read"/>
          <property name="CanPlay" type="b" access="read"/>
          <property name="CanPause" type="b" access="read"/>
          <property name="CanSeek" type="b" access="read"/>
          <property name="CanControl" type="b" access="read"/>
        </interface>
        """);

    private static readonly string[] s_supportedSchemes = ["file"];
    private static readonly string[] s_supportedMime = ["audio/mpeg", "audio/flac", "audio/ogg", "audio/x-wav", "audio/wav"];

    private readonly Lock _lock = new();
    private DBusConnection? _connection;
    private string _title = string.Empty;
    private string _artist = string.Empty;
    private string _album = string.Empty;
    private long _lengthUs;
    private long _trackSerial;
    private PlaybackState _state = PlaybackState.Stopped;
    private long _positionUs;
    private long _positionStamp = Environment.TickCount64;
    private double _volume = 1.0;
    private bool _disposed;

    /// <summary>Comando recibido (comando, argumento en segundos). Se invoca en un hilo del pool.</summary>
    public event Action<MediaCommand, double>? CommandReceived;

    /// <summary>Petición de traer la ventana al frente.</summary>
    public event Action? RaiseRequested;

    /// <summary>Petición de cerrar la aplicación.</summary>
    public event Action? QuitRequested;

    /// <summary>Petición de cambiar el volumen (0–1).</summary>
    public event Action<double>? VolumeRequested;

    public string Path => ObjectPathValue;

    public bool HandlesChildPaths => false;

    public bool IsConnected => _connection is not null;

    public string BusName { get; private set; } = BusNameBase;

    /// <summary>Conecta al bus de sesión. Devuelve <c>false</c> si no hay D-Bus (servidor sin escritorio, contenedor…).</summary>
    public async Task<bool> StartAsync()
    {
        string? address = DBusAddress.Session;
        if (string.IsNullOrEmpty(address))
        {
            Logger.Info(LogCategory.Platform, $"MPRIS disabled: no D-Bus session bus");
            return false;
        }

        var connection = new DBusConnection(address);
        try
        {
            await connection.ConnectAsync().ConfigureAwait(false);
            connection.AddMethodHandler(this);
            BusName = BusNameBase;
            if (!await connection.TryRequestNameAsync(BusName, RequestNameOptions.None).ConfigureAwait(false))
            {
                // Segunda instancia: nombre único según la especificación MPRIS.
                BusName = BusNameBase + ".instance" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await connection.RequestNameAsync(BusName, RequestNameOptions.None).ConfigureAwait(false);
            }

            _connection = connection;
            Logger.Info(LogCategory.Platform, $"MPRIS registered as {BusName}");
            return true;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or System.IO.IOException or System.Net.Sockets.SocketException or InvalidOperationException or ObjectDisposedException)
        {
            connection.Dispose();
            Logger.Warning(LogCategory.Platform, $"MPRIS unavailable: {ex.Message}");
            return false;
        }
    }

    public void UpdateMetadata(string title, string artist, string album, double durationSeconds)
    {
        lock (_lock)
        {
            _title = title;
            _artist = artist;
            _album = album;
            _lengthUs = double.IsFinite(durationSeconds) && durationSeconds > 0 ? (long)(durationSeconds * 1_000_000) : 0;
            _trackSerial++;
        }

        EmitPlayerPropertiesChanged(metadata: true, status: false);
    }

    public void UpdatePlayback(PlaybackState state, double positionSeconds)
    {
        bool statusChanged;
        bool seeked;
        long position = double.IsFinite(positionSeconds) && positionSeconds > 0 ? (long)(positionSeconds * 1_000_000) : 0;
        lock (_lock)
        {
            long expected = CurrentPositionUnsafe();
            statusChanged = MapStatus(_state) != MapStatus(state);
            seeked = Math.Abs(expected - position) > 1_000_000;
            _state = state;
            _positionUs = position;
            _positionStamp = Environment.TickCount64;
        }

        if (statusChanged)
        {
            EmitPlayerPropertiesChanged(metadata: false, status: true);
        }

        if (seeked)
        {
            EmitSeeked(position);
        }
    }

    public void UpdateVolume(double volume)
    {
        lock (_lock)
        {
            _volume = Math.Clamp(volume, 0, 1);
        }
    }

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        try
        {
            Handle(context);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
        {
            if (!context.ReplySent && !context.NoReplyExpected)
            {
                context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", ex.Message);
            }
        }

        return ValueTask.CompletedTask;
    }

    private void Handle(MethodContext context)
    {
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml([s_rootXml, s_playerXml], ReadOnlySpan<string>.Empty);
            return;
        }

        Message request = context.Request;
        string iface = request.InterfaceAsString ?? string.Empty;
        string member = request.MemberAsString ?? string.Empty;

        if (iface == PropertiesInterface)
        {
            HandleProperties(context, member);
            return;
        }

        if (iface == RootInterface)
        {
            switch (member)
            {
                case "Raise": RaiseRequested?.Invoke(); break;
                case "Quit": QuitRequested?.Invoke(); break;
                default: context.ReplyUnknownMethodError(); return;
            }

            ReplyEmpty(context);
            return;
        }

        if (iface == PlayerInterface)
        {
            switch (member)
            {
                case "Next": Raise(MediaCommand.Next); break;
                case "Previous": Raise(MediaCommand.Previous); break;
                case "Pause": Raise(MediaCommand.Pause); break;
                case "PlayPause": Raise(MediaCommand.TogglePlayPause); break;
                case "Stop": Raise(MediaCommand.Stop); break;
                case "Play": Raise(MediaCommand.Play); break;
                case "Seek":
                {
                    Reader reader = request.GetBodyReader();
                    long offsetUs = reader.ReadInt64();
                    Raise(MediaCommand.SeekRelative, offsetUs / 1_000_000.0);
                    break;
                }

                case "SetPosition":
                {
                    Reader reader = request.GetBodyReader();
                    string trackId = reader.ReadObjectPathAsString();
                    long positionUs = reader.ReadInt64();
                    bool current;
                    lock (_lock)
                    {
                        current = trackId == CurrentTrackIdUnsafe();
                    }

                    if (current && positionUs >= 0)
                    {
                        Raise(MediaCommand.SeekTo, positionUs / 1_000_000.0);
                    }

                    break;
                }

                case "OpenUri":
                    context.ReplyError("org.mpris.MediaPlayer2.Player.Error.NotSupported", "OpenUri is not supported");
                    return;
                default:
                    context.ReplyUnknownMethodError();
                    return;
            }

            ReplyEmpty(context);
            return;
        }

        context.ReplyUnknownMethodError();
    }

    private void HandleProperties(MethodContext context, string member)
    {
        Reader reader = context.Request.GetBodyReader();
        switch (member)
        {
            case "Get":
            {
                string iface = reader.ReadString();
                string name = reader.ReadString();
                MessageWriter writer = context.CreateReplyWriter("v");
                try
                {
                    if (!WritePropertyVariant(ref writer, iface, name))
                    {
                        writer.Dispose();
                        context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", name);
                        return;
                    }

                    context.Reply(writer.CreateMessage());
                }
                finally
                {
                    writer.Dispose();
                }

                return;
            }

            case "GetAll":
            {
                string iface = reader.ReadString();
                MessageWriter writer = context.CreateReplyWriter("a{sv}");
                try
                {
                    WriteAllProperties(ref writer, iface);
                    context.Reply(writer.CreateMessage());
                }
                finally
                {
                    writer.Dispose();
                }

                return;
            }

            case "Set":
            {
                string iface = reader.ReadString();
                string name = reader.ReadString();
                VariantValue value = reader.ReadVariantValue();
                if (iface == PlayerInterface && name == "Volume")
                {
                    double requested = value.GetDouble();
                    if (!double.IsFinite(requested))
                    {
                        context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "Volume must be finite");
                        return;
                    }

                    double volume = Math.Clamp(requested, 0, 1);
                    UpdateVolume(volume);
                    VolumeRequested?.Invoke(volume);
                }

                // Rate es fijo (1.0): se acepta y se ignora, como permite la especificación.
                ReplyEmpty(context);
                return;
            }

            default:
                context.ReplyUnknownMethodError();
                return;
        }
    }

    private bool WritePropertyVariant(ref MessageWriter w, string iface, string name)
    {
        lock (_lock)
        {
            if (iface == RootInterface)
            {
                switch (name)
                {
                    case "CanQuit": w.WriteVariantBool(true); return true;
                    case "CanRaise": w.WriteVariantBool(true); return true;
                    case "HasTrackList": w.WriteVariantBool(false); return true;
                    case "Identity": w.WriteVariantString("Monshou No Music"); return true;
                    case "DesktopEntry": w.WriteVariantString("monshounomusic"); return true;
                    case "SupportedUriSchemes": w.WriteSignature("as"); w.WriteArray(s_supportedSchemes); return true;
                    case "SupportedMimeTypes": w.WriteSignature("as"); w.WriteArray(s_supportedMime); return true;
                    default: return false;
                }
            }

            if (iface != PlayerInterface)
            {
                return false;
            }

            switch (name)
            {
                case "PlaybackStatus": w.WriteVariantString(MapStatus(_state)); return true;
                case "Rate":
                case "MinimumRate":
                case "MaximumRate": w.WriteVariantDouble(1.0); return true;
                case "Metadata": w.WriteSignature("a{sv}"); WriteMetadataUnsafe(ref w); return true;
                case "Volume": w.WriteVariantDouble(_volume); return true;
                case "Position": w.WriteVariantInt64(CurrentPositionUnsafe()); return true;
                case "CanGoNext":
                case "CanGoPrevious":
                case "CanPlay":
                case "CanPause":
                case "CanControl": w.WriteVariantBool(true); return true;
                case "CanSeek": w.WriteVariantBool(_lengthUs > 0); return true;
                default: return false;
            }
        }
    }

    private void WriteAllProperties(ref MessageWriter w, string iface)
    {
        ReadOnlySpan<string> names = iface == RootInterface
            ? ["CanQuit", "CanRaise", "HasTrackList", "Identity", "DesktopEntry", "SupportedUriSchemes", "SupportedMimeTypes"]
            : iface == PlayerInterface
                ? ["PlaybackStatus", "Rate", "Metadata", "Volume", "Position", "MinimumRate", "MaximumRate", "CanGoNext", "CanGoPrevious", "CanPlay", "CanPause", "CanSeek", "CanControl"]
                : [];
        ArrayStart dict = w.WriteDictionaryStart();
        foreach (string name in names)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString(name);
            WritePropertyVariant(ref w, iface, name);
        }

        w.WriteDictionaryEnd(dict);
    }

    /// <summary>Escribe el diccionario Metadata (sin variante envolvente). Requiere <see cref="_lock"/>.</summary>
    private void WriteMetadataUnsafe(ref MessageWriter w)
    {
        ArrayStart dict = w.WriteDictionaryStart();
        w.WriteDictionaryEntryStart();
        w.WriteString("mpris:trackid");
        w.WriteVariantObjectPath(CurrentTrackIdUnsafe());
        if (_lengthUs > 0)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString("mpris:length");
            w.WriteVariantInt64(_lengthUs);
        }

        if (_title.Length > 0)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString("xesam:title");
            w.WriteVariantString(_title);
        }

        if (_album.Length > 0)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString("xesam:album");
            w.WriteVariantString(_album);
        }

        if (_artist.Length > 0)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString("xesam:artist");
            w.WriteSignature("as");
            w.WriteArray(new[] { _artist });
        }

        w.WriteDictionaryEnd(dict);
    }

    private void EmitPlayerPropertiesChanged(bool metadata, bool status)
    {
        DBusConnection? connection = _connection;
        if (connection is null)
        {
            return;
        }

        MessageWriter w = connection.GetMessageWriter();
        try
        {
            w.WriteSignalHeader(null, ObjectPathValue, PropertiesInterface, "PropertiesChanged", "sa{sv}as");
            w.WriteString(PlayerInterface);
            lock (_lock)
            {
                ArrayStart dict = w.WriteDictionaryStart();
                if (metadata)
                {
                    w.WriteDictionaryEntryStart();
                    w.WriteString("Metadata");
                    w.WriteSignature("a{sv}");
                    WriteMetadataUnsafe(ref w);
                    w.WriteDictionaryEntryStart();
                    w.WriteString("CanSeek");
                    w.WriteVariantBool(_lengthUs > 0);
                }

                if (status)
                {
                    w.WriteDictionaryEntryStart();
                    w.WriteString("PlaybackStatus");
                    w.WriteVariantString(MapStatus(_state));
                }

                w.WriteDictionaryEnd(dict);
            }

            w.WriteArray(Array.Empty<string>());
            connection.TrySendMessage(w.CreateMessage());
        }
        finally
        {
            w.Dispose();
        }
    }

    private void EmitSeeked(long positionUs)
    {
        DBusConnection? connection = _connection;
        if (connection is null)
        {
            return;
        }

        MessageWriter w = connection.GetMessageWriter();
        try
        {
            w.WriteSignalHeader(null, ObjectPathValue, PlayerInterface, "Seeked", "x");
            w.WriteInt64(positionUs);
            connection.TrySendMessage(w.CreateMessage());
        }
        finally
        {
            w.Dispose();
        }
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected)
        {
            return;
        }

        MessageWriter writer = context.CreateReplyWriter(null!);
        try
        {
            context.Reply(writer.CreateMessage());
        }
        finally
        {
            writer.Dispose();
        }
    }

    private void Raise(MediaCommand command, double argument = 0) => CommandReceived?.Invoke(command, argument);

    private string CurrentTrackIdUnsafe() =>
        _trackSerial == 0 ? NoTrackPath : "/com/monshounomusic/track/" + _trackSerial.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private long CurrentPositionUnsafe()
    {
        if (_state != PlaybackState.Playing)
        {
            return _positionUs;
        }

        long elapsedUs = (Environment.TickCount64 - _positionStamp) * 1000;
        long position = _positionUs + elapsedUs;
        return _lengthUs > 0 ? Math.Min(position, _lengthUs) : position;
    }

    private static string MapStatus(PlaybackState state) => state switch
    {
        PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Loading => "Playing",
        PlaybackState.Paused => "Paused",
        _ => "Stopped",
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DBusConnection? connection = Interlocked.Exchange(ref _connection, null);
        connection?.Dispose();
    }
}
