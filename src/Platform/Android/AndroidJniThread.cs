using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.Platform.Android;

/// <summary>
/// Hilo dedicado y de vida larga para las llamadas al plugin que llegan desde hilos del pool de .NET.
/// <para>Godot adjunta a la JVM cualquier hilo que llama a un singleton JNI y nunca lo desadjunta. Los hilos del
/// pool terminan cuando quedan ociosos, y ART encuentra entonces hilos nativos que salen adjuntados. Además, las
/// llamadas concurrentes desde muchos hilos (cargas de carátula, escáner, saltos de pista) llegaban al plugin
/// sin orden. Todas pasan ahora por este hilo; el hilo principal, el de audio y los demás hilos propios siguen
/// llamando directamente.</para>
/// </summary>
internal sealed class AndroidJniThread : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new(new ConcurrentQueue<Action>());
    private readonly Thread _thread;

    public AndroidJniThread()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "MonshouNoMusic.Jni",
        };
        _thread.Start();
    }

    /// <summary>Las llamadas desde este hilo pueden ir directas al plugin.</summary>
    public static bool MustMarshal => Thread.CurrentThread.IsThreadPoolThread;

    public bool IsCurrent => Thread.CurrentThread == _thread;

    /// <summary>Ejecuta <paramref name="call"/> en el hilo JNI y espera su resultado.</summary>
    public T Invoke<T>(Func<T> call)
    {
        if (IsCurrent || _queue.IsAddingCompleted)
        {
            return call();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try
                {
                    tcs.TrySetResult(call());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
        }
        catch (InvalidOperationException)
        {
            return call(); // cerrando la app
        }

        return tcs.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(500);
    }

    private void Run()
    {
        foreach (Action action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Logger.Exception(LogCategory.Platform, ex, "AndroidJniThread");
            }
        }
    }
}
