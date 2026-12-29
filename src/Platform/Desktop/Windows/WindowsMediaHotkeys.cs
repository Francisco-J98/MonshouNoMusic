using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Logging;

namespace MonshouNoMusic.Platform.Desktop.Windows;

/// <summary>
/// Teclas multimedia globales en Windows mediante <c>RegisterHotKey</c> sobre un hilo dedicado con
/// su propia cola de mensajes (hotkeys de hilo, <c>hWnd = NULL</c>): funcionan con la ventana sin foco
/// o minimizada. Si otra app ya registró una tecla (p. ej. un reproductor abierto), esa tecla se omite
/// y se informa en el log; la tecla seguirá funcionando con la ventana enfocada vía Godot.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsMediaHotkeys : IDisposable
{
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkMediaNextTrack = 0xB0;
    private const uint VkMediaPrevTrack = 0xB1;
    private const uint VkMediaStop = 0xB2;
    private const uint VkMediaPlayPause = 0xB3;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new(false);
    private volatile uint _threadId;
    private int _registeredMask;
    private bool _disposed;

    public WindowsMediaHotkeys()
    {
        _thread = new Thread(Run)
        {
            Name = "MonshouNoMusic.MediaHotkeys",
            IsBackground = true,
        };
    }

    /// <summary>Se invoca en el hilo de hotkeys: el consumidor debe encolar (no tocar nodos).</summary>
    public event Action<MediaCommand>? CommandReceived;

    /// <summary>Bits 0–3: Next, Previous, Stop, PlayPause registrados con éxito.</summary>
    public int RegisteredMask => Volatile.Read(ref _registeredMask);

    public void Start()
    {
        _thread.Start();
        _started.Wait(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        // Fuerza la creación de la cola de mensajes del hilo antes de registrar.
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
        int mask = 0;
        mask |= Register(1, VkMediaNextTrack) ? 1 : 0;
        mask |= Register(2, VkMediaPrevTrack) ? 2 : 0;
        mask |= Register(3, VkMediaStop) ? 4 : 0;
        mask |= Register(4, VkMediaPlayPause) ? 8 : 0;
        Volatile.Write(ref _registeredMask, mask);
        _started.Set();

        while (GetMessage(out Msg msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.Message != WmHotkey)
            {
                continue;
            }

            MediaCommand command = msg.WParam.ToInt64() switch
            {
                1 => MediaCommand.Next,
                2 => MediaCommand.Previous,
                3 => MediaCommand.Stop,
                4 => MediaCommand.TogglePlayPause,
                _ => MediaCommand.None,
            };
            if (command != MediaCommand.None)
            {
                CommandReceived?.Invoke(command);
            }
        }

        for (int id = 1; id <= 4; id++)
        {
            UnregisterHotKey(IntPtr.Zero, id);
        }
    }

    private static bool Register(int id, uint vk)
    {
        if (RegisterHotKey(IntPtr.Zero, id, ModNoRepeat, vk))
        {
            return true;
        }

        Logger.Warning(LogCategory.Platform, $"Global media key 0x{vk:X2} already taken by another application (error {Marshal.GetLastPInvokeError()})");
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(1));
        }

        _started.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr HWnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
        public uint Private;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
