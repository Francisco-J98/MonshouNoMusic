using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MonshouNoMusic.Core.Logging;

/// <summary>
/// Logger global sin asignaciones en el lado productor.
/// <para>
/// Productores (cualquier hilo) copian el mensaje a una cola circular preasignada de
/// <see cref="LogEntry"/> (structs por valor). Un hilo de fondo dedicado drena la cola y escribe
/// en los <see cref="ILogSink"/>. Si la cola se llena, los mensajes se descartan y se contabilizan
/// en <see cref="DroppedCount"/> (el productor nunca se bloquea esperando E/S).
/// </para>
/// <para>
/// En el callback de audio en tiempo real solo deben registrarse errores; el resto de
/// subsistemas puede usar cualquier nivel.
/// </para>
/// </summary>
public static class Logger
{
    private const int DefaultQueueCapacity = 1024;
    private const int IdleWaitMilliseconds = 100;

    private static readonly Lock s_gate = new();
    private static readonly ManualResetEventSlim s_signal = new(false);
    private static LogEntry[] s_queue = new LogEntry[DefaultQueueCapacity];
    private static int s_head;
    private static int s_count;
    private static long s_dropped;
    private static ILogSink[] s_sinks = [];
    private static Thread? s_worker;
    private static volatile bool s_running;
    private static volatile LogLevel s_minimumLevel = LogLevel.Info;

    /// <summary>Nivel mínimo global.</summary>
    public static LogLevel MinimumLevel
    {
        get => s_minimumLevel;
        set => s_minimumLevel = value;
    }

    /// <summary>Mensajes descartados por cola llena desde el arranque.</summary>
    public static long DroppedCount => Interlocked.Read(ref s_dropped);

    /// <summary>Indica si el hilo consumidor está activo.</summary>
    public static bool IsRunning => s_running;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsEnabled(LogLevel level) => level >= s_minimumLevel && level != LogLevel.None;

    /// <summary>
    /// Inicia el hilo consumidor. Llamar una vez durante el arranque (no es hot-path).
    /// Los mensajes emitidos antes de <c>Start</c> quedan en cola y se escriben al iniciar.
    /// </summary>
    public static void Start(LogLevel minimumLevel, int queueCapacity, params ReadOnlySpan<ILogSink> sinks)
    {
        lock (s_gate)
        {
            if (s_running)
            {
                return;
            }

            if (queueCapacity > 0 && queueCapacity != s_queue.Length && s_count == 0)
            {
                s_queue = new LogEntry[queueCapacity];
                s_head = 0;
            }

            s_sinks = sinks.ToArray();
            s_minimumLevel = minimumLevel;
            s_running = true;
            s_worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "MonshouNoMusic.Logger",
                Priority = ThreadPriority.BelowNormal,
            };
            s_worker.Start();
        }
    }

    /// <summary>Añade un destino en caliente (copy-on-write; no es hot-path).</summary>
    public static void AddSink(ILogSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (s_gate)
        {
            ILogSink[] current = s_sinks;
            var next = new ILogSink[current.Length + 1];
            current.CopyTo(next, 0);
            next[^1] = sink;
            s_sinks = next;
        }
    }

    /// <summary>Detiene el consumidor tras drenar la cola y vuelca los destinos.</summary>
    public static void Shutdown(int timeoutMilliseconds = 2000)
    {
        Thread? worker;
        lock (s_gate)
        {
            if (!s_running)
            {
                return;
            }

            s_running = false;
            worker = s_worker;
            s_worker = null;
        }

        s_signal.Set();
        worker?.Join(timeoutMilliseconds);
        DrainOnce();
        FlushSinks();
    }

    /// <summary>Fuerza el volcado síncrono de la cola (usar antes de un cierre o crash handler).</summary>
    public static void Flush()
    {
        DrainOnce();
        FlushSinks();
    }

    public static void Trace(LogCategory category, ReadOnlySpan<char> message) => Log(LogLevel.Trace, category, message);

    public static void Debug(LogCategory category, ReadOnlySpan<char> message) => Log(LogLevel.Debug, category, message);

    public static void Info(LogCategory category, ReadOnlySpan<char> message) => Log(LogLevel.Info, category, message);

    public static void Warning(LogCategory category, ReadOnlySpan<char> message) => Log(LogLevel.Warning, category, message);

    public static void Error(LogCategory category, ReadOnlySpan<char> message) => Log(LogLevel.Error, category, message);

    public static void Critical(LogCategory category, ReadOnlySpan<char> message) => Log(LogLevel.Critical, category, message);

    /// <summary>
    /// Registra una excepción. Fuera de hot-paths: la propia excepción ya implica asignaciones.
    /// Escribe tipo + mensaje en un registro y la traza de pila en registros sucesivos.
    /// </summary>
    public static void Exception(LogCategory category, Exception exception, ReadOnlySpan<char> context = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (!IsEnabled(LogLevel.Error))
        {
            return;
        }

        Log(LogLevel.Error, category, $"{context} {exception.GetType().Name}: {exception.Message}");
        string? stack = exception.StackTrace;
        if (stack is null)
        {
            return;
        }

        foreach (Range line in stack.AsSpan().Split('\n'))
        {
            ReadOnlySpan<char> text = stack.AsSpan()[line].TrimEnd('\r');
            if (!text.IsEmpty)
            {
                Log(LogLevel.Error, category, text);
            }
        }
    }

    /// <summary>Registra un mensaje literal (sin formateo).</summary>
    public static void Log(LogLevel level, LogCategory category, ReadOnlySpan<char> message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        Enqueue(level, category, message);
    }

    /// <summary>
    /// Registra un mensaje interpolado sin asignaciones:
    /// <c>Logger.Log(LogLevel.Info, LogCategory.Audio, $"Pos {seconds:F2}s")</c>.
    /// Si el nivel está deshabilitado los argumentos no se evalúan.
    /// </summary>
    public static void Log(
        LogLevel level,
        LogCategory category,
        [InterpolatedStringHandlerArgument("level")] ref LogInterpolatedStringHandler message)
    {
        if (!message.IsEnabled)
        {
            return;
        }

        Enqueue(level, category, message.Text);
        message.Release();
    }

    private static void Enqueue(LogLevel level, LogCategory category, ReadOnlySpan<char> message)
    {
        long timestamp = DateTime.UtcNow.Ticks;
        int threadId = Environment.CurrentManagedThreadId;
        bool urgent = level >= LogLevel.Error;

        lock (s_gate)
        {
            LogEntry[] queue = s_queue;
            if (s_count == queue.Length)
            {
                s_dropped++;
                return;
            }

            ref LogEntry slot = ref queue[(s_head + s_count) % queue.Length];
            slot.TimestampUtcTicks = timestamp;
            slot.ThreadId = threadId;
            slot.Level = level;
            slot.Category = category;
            slot.Message.Set(message);
            s_count++;
        }

        if (urgent)
        {
            s_signal.Set();
        }
    }

    private static void WorkerLoop()
    {
        while (s_running)
        {
            s_signal.Wait(IdleWaitMilliseconds);
            s_signal.Reset();
            if (DrainOnce() > 0)
            {
                FlushSinks();
            }
        }
    }

    private static int DrainOnce()
    {
        int drained = 0;
        LogEntry entry = default;
        while (true)
        {
            ILogSink[] sinks;
            lock (s_gate)
            {
                if (s_count == 0)
                {
                    break;
                }

                entry = s_queue[s_head];
                s_head = (s_head + 1) % s_queue.Length;
                s_count--;
                sinks = s_sinks;
            }

            drained++;
            for (int i = 0; i < sinks.Length; i++)
            {
                ILogSink sink = sinks[i];
                if (entry.Level < sink.MinimumLevel)
                {
                    continue;
                }

                try
                {
                    sink.Write(in entry);
                }
                catch (System.Exception)
                {
                    // Un destino defectuoso nunca debe tumbar el logger ni la aplicación.
                }
            }
        }

        return drained;
    }

    private static void FlushSinks()
    {
        ILogSink[] sinks = s_sinks;
        for (int i = 0; i < sinks.Length; i++)
        {
            try
            {
                sinks[i].Flush();
            }
            catch (System.Exception)
            {
                // Ignorado intencionadamente: ver DrainOnce.
            }
        }
    }
}
