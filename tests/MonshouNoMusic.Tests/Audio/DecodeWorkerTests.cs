using System;
using System.IO;
using System.Threading;
using MonshouNoMusic.Audio.Decoding;
using MonshouNoMusic.Core.Contracts.Audio;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;

namespace MonshouNoMusic.Tests.Audio;

/// <summary>
/// 1.0.7: <see cref="DecodeWorker.Remove"/> no vuelve mientras el worker está dentro de la fuente. Antes, al
/// saltar de pista rápido, la fuente se liberaba a mitad de un <c>Read</c>: el búfer del decodificador volvía
/// al <c>ArrayPool</c> mientras se seguía escribiendo en él.
/// </summary>
public class DecodeWorkerTests
{
    [Fact]
    public void Remove_WaitsForTheBlockBeingDecoded()
    {
        using var worker = new DecodeWorker();
        for (int round = 0; round < 5; round++)
        {
            var decoder = new SlowDecoder();
            var source = new ManagedSource(decoder, 0.5f, decoder.SampleRate);
            Assert.True(worker.Add(source));
            Assert.True(decoder.ReadStarted.Wait(TimeSpan.FromSeconds(5)), "el worker no empezó a decodificar");

            worker.Remove(source);
            source.Dispose();

            Assert.False(decoder.DisposedDuringRead, "la fuente se liberó con el worker dentro de Read");
        }
    }

    /// <summary>Decodificador que tarda en cada bloque y detecta que lo liberen mientras lee.</summary>
    private sealed class SlowDecoder : IAudioDecoder
    {
        private int _inRead;

        public ManualResetEventSlim ReadStarted { get; } = new(false);

        public bool DisposedDuringRead { get; private set; }

        public AudioFormat Format => AudioFormat.Flac;

        public int SampleRate => 44100;

        public int Channels => 2;

        public long TotalFrames => -1;

        public long PositionFrames => 0;

        public ErrorCode LastError => ErrorCode.None;

        public Result Open(Stream stream, bool leaveOpen) => Result.Ok;

        public int Read(Span<float> interleaved)
        {
            Volatile.Write(ref _inRead, 1);
            ReadStarted.Set();
            Thread.Sleep(50);
            interleaved.Clear();
            Volatile.Write(ref _inRead, 0);
            return interleaved.Length;
        }

        public Result SeekToFrame(long frame) => Result.Ok;

        public void Dispose()
        {
            if (Volatile.Read(ref _inRead) != 0)
            {
                DisposedDuringRead = true;
            }
        }
    }
}
