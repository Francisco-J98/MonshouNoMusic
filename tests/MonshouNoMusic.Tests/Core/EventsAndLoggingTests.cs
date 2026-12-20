using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Logging;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Core;

public class EventTests
{
    private sealed class Listener : IEventListener<TrackChangedEvent>
    {
        public int Count;
        public TrackId Last;

        public void OnEvent(in TrackChangedEvent e)
        {
            Count++;
            Last = e.Current;
        }
    }

    private sealed class Unsubscriber(EventChannel<TrackChangedEvent> channel) : IEventListener<TrackChangedEvent>
    {
        public int Count;

        public void OnEvent(in TrackChangedEvent e)
        {
            Count++;
            channel.Unsubscribe(this);
        }
    }

    [Fact]
    public void Publish_ReachesAllListenersWithoutAllocating()
    {
        var ch = new EventChannel<TrackChangedEvent>();
        var a = new Listener();
        var b = new Listener();
        ch.Subscribe(a);
        ch.Subscribe(b);
        ch.Subscribe(a); // duplicado ignorado
        Assert.Equal(2, ch.ListenerCount);
        var ev = new TrackChangedEvent(new TrackId(1), new TrackId(2), 0, true);
        Assert.Equal(0, Alloc.Measure(() => ch.Publish(in ev)));
        Assert.Equal(new TrackId(2), b.Last);
        Assert.Equal(a.Count, b.Count);
    }

    [Fact]
    public void Unsubscribe_DuringPublish_IsSafe()
    {
        var ch = new EventChannel<TrackChangedEvent>();
        var u = new Unsubscriber(ch);
        var l = new Listener();
        ch.Subscribe(u);
        ch.Subscribe(l);
        ch.Publish(new TrackChangedEvent());
        ch.Publish(new TrackChangedEvent());
        Assert.Equal(1, u.Count);
        Assert.Equal(2, l.Count);
        ch.Clear();
        Assert.Equal(0, ch.ListenerCount);
    }

    [Fact]
    public void Deferred_QueuesFromAnyThread_DispatchesOnCaller()
    {
        var ch = new EventChannel<TrackChangedEvent>();
        var l = new Listener();
        ch.Subscribe(l);
        var deferred = new DeferredEventChannel<TrackChangedEvent>(ch, 1024);
        Parallel.For(0, 500, i => deferred.Enqueue(new TrackChangedEvent(TrackId.None, new TrackId(i + 1), i, false)));
        Assert.Equal(0, l.Count);
        int dispatched = 0;
        while (deferred.Dispatch() is int n && n > 0)
        {
            dispatched += n;
        }

        Assert.Equal(500, dispatched);
        Assert.Equal(500, l.Count);
        var ev = new TrackChangedEvent();
        Assert.Equal(0, Alloc.Measure(() =>
        {
            deferred.Enqueue(in ev);
            deferred.Dispatch();
        }));
    }

    [Fact]
    public void Deferred_Overflow_DropsOldestAndCounts()
    {
        var ch = new EventChannel<TrackChangedEvent>();
        var l = new Listener();
        ch.Subscribe(l);
        var deferred = new DeferredEventChannel<TrackChangedEvent>(ch, 4, overwriteOldest: true);
        for (int i = 1; i <= 10; i++)
        {
            deferred.Enqueue(new TrackChangedEvent(TrackId.None, new TrackId(i), 0, false));
        }

        deferred.Dispatch();
        Assert.True(deferred.DroppedCount > 0);
        Assert.Equal(new TrackId(10), l.Last);
    }

    [Fact]
    public void Hub_DispatchDeferred_ForwardsEveryChannel()
    {
        var hub = new AppEventHub();
        var l = new Listener();
        hub.TrackChanged.Subscribe(l);
        hub.DeferredTrackChanged.Enqueue(new TrackChangedEvent(TrackId.None, new TrackId(5), 0, false));
        Assert.True(hub.DispatchDeferred() >= 1);
        Assert.Equal(new TrackId(5), l.Last);
    }
}

public class ResultAndRegistryTests
{
    [Fact]
    public void Result_SemanticsAndEquality()
    {
        Assert.True(Result.Ok.IsSuccess);
        Result f = Result.Fail(ErrorCode.FileNotFound, "x");
        Assert.True(f.IsFailure);
        Assert.Equal(Result.Fail(ErrorCode.FileNotFound, "x"), f);
        Assert.NotEqual(Result.Fail(ErrorCode.FileNotFound, "y"), f);
        Result<int> r = 5;
        Assert.True(r.TryGetValue(out int v) && v == 5);
        Assert.Equal(7, Result<int>.Fail(ErrorCode.Unknown).GetValueOrDefault(7));
        Assert.Equal(ErrorCode.Unknown, Result<int>.Fail(ErrorCode.Unknown).AsResult().Error);
    }

    private interface IFoo;

    private sealed class Foo : IFoo, IDisposable
    {
        public bool Disposed;

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Registry_RegistersResolvesAndDisposes()
    {
        var foo = new Foo();
        var reg = new ServiceRegistry();
        reg.Register<IFoo>(foo);
        Assert.True(reg.IsRegistered<IFoo>());
        Assert.Same(foo, reg.Get<IFoo>());
        Assert.False(reg.TryGet(out string? _));
        Assert.Throws<InvalidOperationException>(() => reg.Get<string>());
        reg.Dispose();
        Assert.True(foo.Disposed);
    }
}

[CollectionDefinition("Logger", DisableParallelization = true)]
public sealed class LoggerCollection;

[Collection("Logger")]
public class LoggerTests
{
    private sealed class CountingSink : ILogSink
    {
        public int Count;
        public string Last = string.Empty;

        public LogLevel MinimumLevel => LogLevel.Trace;

        public void Write(in LogEntry entry)
        {
            Interlocked.Increment(ref Count);
            Last = entry.Message.AsSpan().ToString();
        }

        public void Flush()
        {
        }
    }

    [Fact]
    public void Producer_IsZeroAllocation_AndConsumerReceivesFormattedMessages()
    {
        // El logger es global: otras pruebas pueden haber dejado mensajes en cola antes de Start.
        // Se drenan primero a un destino descartable para empezar con la cola vacía.
        Logger.Start(LogLevel.Trace, 8192, new CountingSink());
        Logger.Shutdown();
        long droppedBefore = Logger.DroppedCount;
        var sink = new CountingSink();
        Logger.Start(LogLevel.Info, 8192, sink);
        try
        {
            int track = 7;
            double pos = 12.345;
            Assert.Equal(0, Alloc.Measure(() => Logger.Log(LogLevel.Debug, LogCategory.Audio, $"pos {pos:F2} track {track}")));
            TimeSpan ts = TimeSpan.FromSeconds(5);
            long allocated = Alloc.Measure(() => Logger.Log(LogLevel.Info, LogCategory.Audio, $"pos {pos:F2} track {track}"), 500, 50)
                + Alloc.Measure(() => Logger.Log(LogLevel.Info, LogCategory.Audio, $"t {ts}"), 500, 50);
            Assert.Equal(0, allocated);
            // 2 × (50 calentamiento + 2 rondas × 500) mensajes; el último encolado es "t 00:00:05".
            const int produced = 2 * (50 + (2 * 500));
            for (int i = 0; i < 100 && sink.Count + (Logger.DroppedCount - droppedBefore) < produced; i++)
            {
                Logger.Flush();
                Thread.Sleep(20);
            }

            Assert.True(sink.Count + (Logger.DroppedCount - droppedBefore) >= produced, $"recibidos {sink.Count}, descartados {Logger.DroppedCount - droppedBefore}");
            Assert.Equal("t 00:00:05", sink.Last);
        }
        finally
        {
            Logger.Shutdown();
        }
    }

    [Fact]
    public void FileSink_RotatesAndFormats()
    {
        using var dir = new TempDir();
        // El mínimo de rotación es 64 KB (valores menores se elevan): 3 000 líneas ≈ 250 KB fuerzan varias rotaciones.
        using (var sink = new FileLogSink(dir.Path, "app", maxBytes: 4096, maxFiles: 3))
        {
            var e = new LogEntry { Level = LogLevel.Warning, Category = LogCategory.Storage, TimestampUtcTicks = DateTime.UtcNow.Ticks, ThreadId = 3 };
            e.Message.Set("mensaje de prueba con acentos: ñ á");
            for (int i = 0; i < 3000; i++)
            {
                sink.Write(in e);
            }

            sink.Flush();
            Assert.Contains("[WRN] [Storage] #3 mensaje de prueba con acentos: ñ á", File.ReadAllText(sink.CurrentPath));
        }

        string[] files = Directory.GetFiles(dir.Path);
        Assert.InRange(files.Length, 2, 4); // activo + como máximo 3 históricos
        Assert.All(files, f => Assert.True(new FileInfo(f).Length <= (64 * 1024) + 512));
    }

    [Fact]
    public void Formatter_FailsGracefullyOnSmallBuffer()
    {
        var e = new LogEntry { Level = LogLevel.Info, Category = LogCategory.General, TimestampUtcTicks = DateTime.UtcNow.Ticks };
        e.Message.Set("hola");
        Assert.False(LogFormatter.TryFormat(in e, stackalloc char[10], out _));
        Span<char> big = stackalloc char[512];
        Assert.True(LogFormatter.TryFormat(in e, big, out int w));
        Assert.EndsWith("hola", big[..w].ToString().TrimEnd('\n', '\r'));
    }
}
