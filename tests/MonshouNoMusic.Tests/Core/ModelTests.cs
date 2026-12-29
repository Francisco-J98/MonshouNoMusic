using System.Globalization;
using System.Reflection;
using System.Text;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Events;
using MonshouNoMusic.Core.Primitives;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Core.Services;

namespace MonshouNoMusic.Tests.Core;

/// <summary>
/// Pruebas diferenciales de las primitivas: miles de operaciones al azar (semilla fija) contra la clase equivalente
/// y evidente de .NET. Tras cada operación, el estado completo tiene que coincidir.
/// </summary>
public class ModelTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(64)]
    public void RingBuffer_BehavesLikeAQueue(int capacity)
    {
        var random = new Random(capacity);
        var ring = new RingBuffer<string>(capacity); // referencias: también comprueba que se sueltan
        var model = new Queue<string>();
        string[] buffer = new string[capacity * 2];
        int next = 0;
        for (int step = 0; step < 20_000; step++)
        {
            int n = random.Next(buffer.Length + 1);
            switch (random.Next(8))
            {
                case 0 or 1:
                    for (int i = 0; i < n; i++)
                    {
                        buffer[i] = (next + i).ToString(CultureInfo.InvariantCulture);
                    }

                    int written = ring.Write(buffer.AsSpan(0, n));
                    Assert.Equal(Math.Min(n, capacity - model.Count), written);
                    for (int i = 0; i < written; i++)
                    {
                        model.Enqueue(buffer[i]);
                    }

                    next += n;
                    break;
                case 2:
                    bool fits = model.Count < capacity;
                    Assert.Equal(fits, ring.TryWrite("uno" + next));
                    if (fits)
                    {
                        model.Enqueue("uno" + next);
                    }

                    next++;
                    break;
                case 3:
                    int read = ring.Read(buffer.AsSpan(0, n));
                    Assert.Equal(Math.Min(n, model.Count), read);
                    for (int i = 0; i < read; i++)
                    {
                        Assert.Equal(model.Dequeue(), buffer[i]);
                    }

                    break;
                case 4:
                    bool any = model.TryDequeue(out string? expected);
                    Assert.Equal(any, ring.TryRead(out string got));
                    Assert.Equal(expected, got);
                    break;
                case 5:
                    int peeked = ring.Peek(buffer.AsSpan(0, n));
                    Assert.Equal(model.Take(n), buffer.Take(peeked));
                    break;
                case 6:
                    int skipped = ring.Skip(n - 1);
                    Assert.Equal(Math.Clamp(n - 1, 0, model.Count), skipped);
                    for (int i = 0; i < skipped; i++)
                    {
                        model.Dequeue();
                    }

                    break;
                default:
                    if (random.Next(50) == 0)
                    {
                        ring.Clear();
                        model.Clear();
                    }

                    break;
            }

            Assert.Equal(model.Count, ring.AvailableToRead);
            Assert.Equal(capacity - model.Count, ring.AvailableToWrite);
            Assert.Equal(model.Count == 0, ring.IsEmpty);
            var slots = (string?[])typeof(RingBuffer<string>).GetField("_buffer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ring)!;
            Assert.Equal(model.Count, slots.Count(s => s is not null)); // lo leído no queda retenido
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(200)]
    public void ValueStringBuilder_BehavesLikeStringBuilder(int initial)
    {
        var random = new Random(initial);
        for (int round = 0; round < 300; round++)
        {
            var sb = new ValueStringBuilder(new char[initial].AsSpan());
            var model = new StringBuilder();
            for (int step = random.Next(40); step >= 0; step--)
            {
                int n = random.Next(30);
                string text = new((char)('a' + (n % 26)), n);
                switch (random.Next(12))
                {
                    case 0: sb.Append('ñ'); model.Append('ñ'); break;
                    case 1: sb.Append('x', n - 3); model.Append('x', Math.Max(0, n - 3)); break;
                    case 2: sb.Append(text.AsSpan()); model.Append(text); break;
                    case 3: sb.Append((string?)null); sb.Append(text); model.Append(text); break;
                    case 4: sb.Append(int.MinValue + n); model.Append(CultureInfo.InvariantCulture, $"{int.MinValue + n}"); break;
                    case 5: sb.Append(long.MaxValue - n, "X"); model.Append(CultureInfo.InvariantCulture, $"{long.MaxValue - n:X}"); break;
                    case 6: sb.Append((uint)n); sb.Append(ulong.MaxValue); model.Append(CultureInfo.InvariantCulture, $"{(uint)n}{ulong.MaxValue}"); break;
                    case 7: sb.Append(n / 7f, "0.00"); sb.Append(n / 7.0); model.Append(CultureInfo.InvariantCulture, $"{n / 7f:0.00}{n / 7.0}"); break;
                    case 8: sb.Append(n % 2 == 0); model.Append(n % 2 == 0 ? "true" : "false"); break;
                    case 9:
                        int at = random.Next(model.Length + 1);
                        sb.Insert(at, text);
                        model.Insert(at, text);
                        break;
                    case 10: text.CopyTo(sb.AppendSpan(n)); model.Append(text); break;
                    default:
                        if (n > 25)
                        {
                            sb.Clear();
                            model.Clear();
                        }
                        else if (n < model.Length)
                        {
                            sb.Length = n;
                            model.Length = n;
                        }

                        sb.EnsureCapacity(n * 10);
                        Assert.True(sb.Capacity >= n * 10);
                        break;
                }

                string want = model.ToString();
                Assert.Equal(want, new string(sb.AsSpan()));
                Assert.Equal(want.Length, sb.Length);
                Assert.True(sb.Capacity >= sb.Length);
                Assert.Equal(want[(want.Length / 2)..], new string(sb.AsSpan(want.Length / 2)));
                Assert.Equal(want.Substring(want.Length / 3, want.Length / 3), new string(sb.AsSpan(want.Length / 3, want.Length / 3)));
                char[] exact = new char[want.Length];
                Assert.True(sb.TryCopyTo(exact, out int copied));
                Assert.Equal((want, want.Length), (new string(exact), copied));
                if (want.Length > 0)
                {
                    Assert.Equal(want[^1], sb[want.Length - 1]);
                    Assert.False(sb.TryCopyTo(exact.AsSpan(1), out copied));
                    Assert.Equal(0, copied);
                }
            }

            Assert.Equal(model.ToString(), sb.ToString());
            Assert.Equal(0, sb.Length); // ToString devuelve el búfer
        }
    }

    private readonly record struct Number(int Value);

    private sealed class Recorder(Action<int>? onEvent = null) : IEventListener<Number>
    {
        public List<int> Seen { get; } = [];

        public void OnEvent(in Number e)
        {
            Seen.Add(e.Value);
            onEvent?.Invoke(e.Value);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public void DeferredChannel_BehavesLikeABoundedQueue(int capacity, bool overwrite)
    {
        var random = new Random(capacity);
        var target = new EventChannel<Number>();
        var listener = new Recorder();
        target.Subscribe(listener);
        var channel = new DeferredEventChannel<Number>(target, capacity, overwrite);
        var model = new List<int>();
        long dropped = 0;
        for (int step = 0; step < 5_000; step++)
        {
            if (random.Next(4) > 0)
            {
                channel.Enqueue(new Number(step));
                if (model.Count < capacity)
                {
                    model.Add(step);
                }
                else
                {
                    dropped++;
                    if (overwrite)
                    {
                        model.RemoveAt(0);
                        model.Add(step);
                    }
                }
            }
            else
            {
                listener.Seen.Clear();
                Assert.Equal(model.Count, channel.Dispatch());
                Assert.Equal(model, listener.Seen);
                model.Clear();
            }

            Assert.Equal(dropped, channel.DroppedCount);
        }

        Assert.True(dropped > 0);
    }

    [Fact]
    public void DeferredChannel_ReentrantDispatchWaitsForTheNextCall()
    {
        var target = new EventChannel<Number>();
        DeferredEventChannel<Number> channel = null!;
        var listener = new Recorder(v =>
        {
            Assert.Equal(0, channel.Dispatch());
            if (v < 3)
            {
                channel.Enqueue(new Number(v + 1));
            }
        });
        channel = new DeferredEventChannel<Number>(target, 4);
        target.Subscribe(listener);
        channel.Enqueue(new Number(1));
        Assert.Equal((1, 1, 1, 0), (channel.Dispatch(), channel.Dispatch(), channel.Dispatch(), channel.Dispatch()));
        Assert.Equal([1, 2, 3], listener.Seen);

        // Un listener que lanza no deja el canal bloqueado.
        var broken = new Recorder(_ => throw new InvalidOperationException());
        target.Subscribe(broken);
        channel.Enqueue(new Number(9));
        Record.Exception(() => channel.Dispatch());
        target.Unsubscribe(broken);
        Assert.Equal(1, target.ListenerCount);
        channel.Enqueue(new Number(10));
        Assert.Equal(1, channel.Dispatch());
        Assert.Equal(10, listener.Seen[^1]);
        target.Clear();
        Assert.Equal(0, target.ListenerCount);
    }

    private sealed class Poolable : IPoolable
    {
        public int Rented;
        public int Returned;

        public void OnRent() => Rented++;

        public void OnReturn() => Returned++;
    }

    [Fact]
    public void Pools_RetainUpToTheLimitAndNotify()
    {
        var destroyed = new List<Poolable>();
        var pool = new ObjectPool<Poolable>(() => new Poolable(), 2, destroyed.Add);
        pool.Prewarm(10);
        Assert.Equal((2, 2, 2), (pool.AvailableCount, pool.TotalCreated, pool.MaxRetained));
        Poolable a = pool.Rent(), b = pool.Rent(), c = pool.Rent();
        Assert.Equal((0, 3, 1, 0), (pool.AvailableCount, pool.TotalCreated, a.Rented, a.Returned));
        pool.Return(a);
        pool.Return(b);
        pool.Return(c);
        Assert.Equal([c], destroyed);
        Assert.Equal((1, 1, 1), (a.Returned, b.Returned, c.Returned));
        Assert.Same(b, pool.Rent());
        pool.Clear();
        Assert.Equal([c, a], destroyed);
        Assert.Equal(0, pool.AvailableCount);

        var shared = new ConcurrentObjectPool<Poolable>(() => new Poolable(), 1);
        Poolable d = shared.Rent(), e = shared.Rent();
        Assert.Equal((0, 1), (shared.AvailableCount, d.Rented));
        shared.Return(d);
        shared.Return(e);
        Assert.Equal((1, 1, 1), (shared.AvailableCount, d.Returned, e.Returned));
        Assert.Same(d, shared.Rent());
        Assert.NotSame(d, shared.Rent());
        Assert.Throws<ArgumentNullException>(() => shared.Return(null!));
        Assert.Throws<InvalidOperationException>(() => new ConcurrentObjectPool<Poolable>(() => null!).Rent());
        Assert.Throws<InvalidOperationException>(() => new ObjectPool<Poolable>(() => null!).Rent());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConcurrentObjectPool<Poolable>(() => new Poolable(), 0));
    }

    private sealed class Service(string name, List<string> log, bool fail = false) : IDisposable
    {
        public void Dispose()
        {
            log.Add(name);
            if (fail)
            {
                throw new InvalidOperationException(name);
            }
        }
    }

    private sealed class AsyncService(List<string> log) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            log.Add("async");
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public void Registry_DisposesOnceInReverseOrderEvenIfOneFails()
    {
        var log = new List<string>();
        var registry = new ServiceRegistry();
        var first = new Service("primero", log);
        registry.Register(first);
        registry.Register<IDisposable>(first); // el mismo objeto con dos contratos
        registry.Register(new AsyncService(log));
        registry.Register<object>(new Service("roto", log, fail: true));
        Assert.Same(first, registry.Get<IDisposable>());
        Assert.True(registry.IsRegistered<Service>());
        Assert.False(registry.IsRegistered<string>());
        Assert.False(registry.TryGet(out string? missing));
        Assert.Null(missing);
        Assert.Throws<InvalidOperationException>(() => registry.Get<string>());
        Assert.Throws<InvalidOperationException>(() => registry.Register(first));
        registry.Dispose();
        registry.Dispose();
        Assert.Equal(["roto", "async", "primero"], log);
        Assert.Throws<ObjectDisposedException>(() => registry.Register("tarde"));
    }

    /// <summary>Edición por lotes: cada campo del parche cambia ese campo y ninguno más.</summary>
    [Fact]
    public void MetadataPatch_TouchesOnlyItsOwnField()
    {
        TrackMetadata source = TrackMetadata.Empty with { Title = "t", Artist = "a", AlbumArtist = "aa", Album = "al", Genre = "g", Composer = "c", Comment = "co", Lyrics = "l", Year = 1, TrackNumber = 2, TrackTotal = 3, DiscNumber = 4, DiscTotal = 5 };
        Assert.True(new TrackMetadataPatch().IsEmpty);
        Assert.Equal(source, new TrackMetadataPatch().ApplyTo(source));
        int fields = 0;
        foreach (PropertyInfo p in typeof(TrackMetadataPatch).GetProperties().Where(p => p.CanWrite))
        {
            var patch = new TrackMetadataPatch();
            object value = p.PropertyType == typeof(string) ? "" : 0; // vaciar también es un cambio
            p.SetValue(patch, value);
            Assert.False(patch.IsEmpty, p.Name);
            TrackMetadata changed = patch.ApplyTo(source);
            foreach (PropertyInfo q in typeof(TrackMetadata).GetProperties().Where(q => q.CanWrite))
            {
                Assert.Equal(q.Name == p.Name ? value : q.GetValue(source), q.GetValue(changed));
            }

            fields++;
        }

        Assert.Equal(12, fields);
    }

    [Fact]
    public void Results_CarryErrorAndDetail()
    {
        Assert.True(Result.Ok.IsSuccess && !Result.Ok.IsFailure);
        Result bad = Result.Fail(ErrorCode.IoError, "disco");
        Assert.True(bad.IsFailure && !bad.IsSuccess);
        Assert.Equal("IoError: disco", bad.ToString());
        Assert.Equal("Ok", Result.Ok.ToString());
        Assert.True(bad == Result.Fail(ErrorCode.IoError, "disco") && bad != Result.Ok && bad != Result.Fail(ErrorCode.IoError, "red"));
        Assert.True(bad.Equals((object)Result.Fail(ErrorCode.IoError, "disco")) && !bad.Equals("x"));
        Assert.ThrowsAny<ArgumentException>(() => Result.Fail(ErrorCode.None));
        Assert.ThrowsAny<ArgumentException>(() => Result<int>.Fail(ErrorCode.None));
        Result<int> good = 7;
        Assert.True(good.TryGetValue(out int v) && v == 7 && good.GetValueOrDefault(1) == 7 && good.AsResult() == Result.Ok);
        Result<int> fail = Result<int>.Fail(ErrorCode.IoError, "disco");
        Assert.False(fail.TryGetValue(out _));
        Assert.Equal((1, bad, "IoError: disco"), (fail.GetValueOrDefault(1), fail.AsResult(), fail.ToString()));
        Assert.Equal("Ok(7)", good.ToString());
    }

    [Fact]
    public void Domain_DerivedValues()
    {
        Assert.False(TrackId.None.IsValid);
        Assert.True(new TrackId(1).IsValid && new PlaylistId(1).IsValid && new LibraryFolderId(1).IsValid && new ArtworkKey(1).IsValid);
        Assert.False(PlaylistId.None.IsValid || LibraryFolderId.None.IsValid || ArtworkKey.None.IsValid);
        TrackId a = new(1), b = new(2);
        Assert.True(a < b && a <= b && b > a && b >= a && a.CompareTo(b) < 0);
        Assert.False(b < a || b <= a || a > b || a >= b);
        TrackMetadata m = TrackMetadata.Empty with { Artist = "x" };
        Assert.Equal(("x", "fichero"), (m.EffectiveAlbumArtist, m.DisplayTitle("fichero")));
        m = m with { AlbumArtist = "y", Title = "t" };
        Assert.Equal(("y", "t"), (m.EffectiveAlbumArtist, m.DisplayTitle("fichero")));
        foreach ((AudioFormat format, DecoderBackend backend, bool lossless) in new[]
        {
            (AudioFormat.Mp3, DecoderBackend.NativeGodotStream, false), (AudioFormat.OggVorbis, DecoderBackend.NativeGodotStream, false),
            (AudioFormat.Wav, DecoderBackend.NativeGodotStream, true), (AudioFormat.Flac, DecoderBackend.ManagedStreaming, true), (AudioFormat.Unknown, DecoderBackend.None, false),
        })
        {
            AudioProperties p = AudioProperties.Unknown with { Format = format };
            Assert.Equal((backend, lossless), (p.Backend, p.IsLossless));
        }
    }
}
