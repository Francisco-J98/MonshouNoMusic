using MonshouNoMusic.Core.Primitives;
using MonshouNoMusic.Tests.Support;
using MonshouNoMusic.Utils.Memory;

namespace MonshouNoMusic.Tests.Core;

public class RingBufferTests
{
    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(1000, 1024)]
    [InlineData(1024, 1024)]
    public void Capacity_IsRoundedUpToPowerOfTwo(int requested, int expected) =>
        Assert.Equal(expected, new RingBuffer<float>(requested).Capacity);

    [Fact]
    public void WriteRead_PreservesOrderAcrossWrapAround()
    {
        var rb = new RingBuffer<float>(1000);
        float[] src = Enumerable.Range(0, 700).Select(i => (float)i).ToArray();
        float[] dst = new float[700];
        Assert.Equal(700, rb.Write(src));
        Assert.Equal(500, rb.Read(dst.AsSpan(0, 500)));
        Assert.Equal(700, rb.Write(src));
        Assert.Equal(700, rb.Read(dst));
        Assert.Equal(500f, dst[0]);
        Assert.Equal(699f, dst[199]);
        Assert.Equal(0f, dst[200]);
        Assert.Equal(499f, dst[699]);
        Assert.Equal(200, rb.Skip(1000));
        Assert.True(rb.IsEmpty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-5)]
    public void Ctor_RejectsTinyCapacity(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RingBuffer<float>(capacity));

    [Fact]
    public void Write_NeverOverwritesUnreadData()
    {
        var rb = new RingBuffer<int>(16);
        Assert.Equal(16, rb.Write(new int[40]));
        Assert.Equal(0, rb.AvailableToWrite);
        Assert.False(rb.TryWrite(1));
    }

    [Fact]
    public void PeekSkipAndSingleItemApis()
    {
        var rb = new RingBuffer<int>(8);
        rb.Write([1, 2, 3, 4]);
        Span<int> peek = stackalloc int[2];
        Assert.Equal(2, rb.Peek(peek));
        Assert.Equal(4, rb.AvailableToRead);
        Assert.Equal(2, rb.Skip(2));
        Assert.True(rb.TryRead(out int v));
        Assert.Equal(3, v);
        Assert.True(rb.TryWrite(9));
        rb.Clear();
        Assert.False(rb.TryRead(out _));
        Assert.Equal(0, rb.Skip(5));
    }

    [Fact]
    public void Spsc_TwoMillionItemsArriveInOrder()
    {
        var rb = new RingBuffer<int>(256);
        const int N = 2_000_000;
        var producer = new Thread(() =>
        {
            int[] b = new int[64];
            int n = 0;
            while (n < N)
            {
                int c = Math.Min(64, N - n);
                for (int i = 0; i < c; i++)
                {
                    b[i] = n + i;
                }

                int written = rb.Write(b.AsSpan(0, c));
                n += written;
                if (written == 0)
                {
                    Thread.Yield();
                }
            }
        });
        producer.Start();
        int[] buf = new int[50];
        int expected = 0;
        bool ordered = true;
        while (expected < N)
        {
            int r = rb.Read(buf);
            for (int i = 0; i < r; i++)
            {
                ordered &= buf[i] == expected++;
            }
        }

        producer.Join();
        Assert.True(ordered);
    }

    [Fact]
    public void ZeroAllocation_WriteRead()
    {
        var rb = new RingBuffer<float>(4096);
        float[] src = new float[256];
        float[] dst = new float[256];
        Assert.Equal(0, Alloc.Measure(() =>
        {
            rb.Write(src);
            rb.Read(dst);
        }));
    }
}

public class ValueStringBuilderTests
{
    [Fact]
    public void GrowsBeyondStackBufferUsingPool()
    {
        var sb = new ValueStringBuilder(stackalloc char[4]);
        sb.Append("Hola mundo largo");
        sb.Append(12345L);
        sb.Append(' ');
        sb.Append(true);
        Assert.Equal("Hola mundo largo12345 true", sb.ToString());
    }

    [Fact]
    public void InsertAppendSpanAndCopy()
    {
        var sb = new ValueStringBuilder(16);
        sb.Append("mundo");
        sb.Insert(0, "hola ");
        Span<char> tail = sb.AppendSpan(1);
        tail[0] = '!';
        sb.Append('-', 3);
        Span<char> dest = stackalloc char[32];
        Assert.True(sb.TryCopyTo(dest, out int written));
        Assert.Equal("hola mundo!---", dest[..written].ToString());
        Assert.False(sb.TryCopyTo(stackalloc char[3], out _));
        sb.Dispose();
    }

    [Fact]
    public void FormatsWithInvariantSpanFormattable()
    {
        var sb = new ValueStringBuilder(stackalloc char[32]);
        sb.Append(3.25f, "F1");
        sb.Append('|');
        sb.Append(255u, "X2");
        Assert.Equal("3.2|FF", sb.ToString().Replace(',', '.'));
    }

    [Fact]
    public void ZeroAllocation_StackAndPooledGrowth()
    {
        Assert.Equal(0, Alloc.Measure(() =>
        {
            var sb = new ValueStringBuilder(stackalloc char[64]);
            sb.Append("Pista ");
            sb.Append(42);
            sb.Append(3.5f, "F1");
            _ = sb.AsSpan();
            sb.Dispose();
        }));
        Assert.Equal(0, Alloc.Measure(() =>
        {
            var sb = new ValueStringBuilder(stackalloc char[8]);
            sb.Append("abcdefghijklmnopqrstuvwxyz0123456789");
            sb.Dispose();
        }));
    }
}

public class PoolTests
{
    [Fact]
    public void ObjectPool_ReusesInstancesWithoutAllocating()
    {
        var pool = new ObjectPool<object>(() => new object(), 8);
        pool.Prewarm(4);
        Assert.Equal(4, pool.TotalCreated);
        Assert.Equal(0, Alloc.Measure(() => pool.Return(pool.Rent())));
        Assert.Equal(4, pool.TotalCreated);
    }

    [Fact]
    public void ObjectPool_DestroysBeyondMaxRetained()
    {
        int destroyed = 0;
        var pool = new ObjectPool<object>(() => new object(), 2, _ => destroyed++);
        object[] items = [pool.Rent(), pool.Rent(), pool.Rent()];
        foreach (object o in items)
        {
            pool.Return(o);
        }

        Assert.Equal(2, pool.AvailableCount);
        Assert.Equal(1, destroyed);
        using (PooledObject<object> scoped = pool.RentScoped())
        {
            Assert.NotNull(scoped.Value);
            Assert.Equal(1, pool.AvailableCount);
        }

        Assert.Equal(2, pool.AvailableCount);
        pool.Clear();
        Assert.Equal(0, pool.AvailableCount);
    }

    [Fact]
    public void ConcurrentObjectPool_IsThreadSafe()
    {
        var pool = new ConcurrentObjectPool<byte[]>(() => new byte[16], 32);
        Parallel.For(0, 100_000, _ =>
        {
            byte[] b = pool.Rent();
            Assert.Equal(16, b.Length);
            pool.Return(b);
        });
    }

    [Fact]
    public void PooledBuffer_ReturnsToArrayPool()
    {
        var buffer = new PooledBuffer<int>(100, clear: true);
        Assert.Equal(100, buffer.Length);
        Assert.All(buffer.Span.ToArray(), v => Assert.Equal(0, v));
        buffer.Dispose();
        Assert.True(buffer.Span.IsEmpty);
        buffer.Dispose();
    }
}

public class FixedTextTests
{
    [Fact]
    public void TruncatesAt256AndFlags()
    {
        var t = new FixedText256();
        t.Set(new string('x', 300));
        Assert.Equal(256, t.Length);
        Assert.True(t.WasTruncated);
        t.Set("corto");
        Assert.Equal("corto", t.AsSpan().ToString());
        Assert.False(t.WasTruncated);
    }
}
