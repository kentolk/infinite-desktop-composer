using System.ComponentModel;
using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Input;

/// <summary>Opt-in hooks on one message-loop thread. No window movement or synthetic input.</summary>
public sealed class WindowsGlobalInputSource : IGlobalInputSource
{
    private readonly IComposerCommandSink sink;
    private readonly Func<DesktopWheelInput, bool>? tryDesktopWheel;
    private readonly Func<ScreenPoint, bool> isDesktopSurface;

    public WindowsGlobalInputSource(IComposerCommandSink sink, Func<DesktopWheelInput, bool>? tryDesktopWheel = null)
        : this(sink, tryDesktopWheel, WindowsDesktopSurfaceHitTest.IsDesktopSurface) { }

    internal WindowsGlobalInputSource(IComposerCommandSink sink, Func<DesktopWheelInput, bool>? tryDesktopWheel,
        Func<ScreenPoint, bool> isDesktopSurface)
    {
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
        this.tryDesktopWheel = tryDesktopWheel;
        this.isDesktopSurface = isDesktopSurface ?? throw new ArgumentNullException(nameof(isDesktopSurface));
    }

    internal static bool TryRouteDesktopWheel(PointerGestureRouter router, ScreenPoint pointer, int delta,
        Func<ScreenPoint, bool> isDesktopSurface, Func<DesktopWheelInput, bool>? tryDesktopWheel)
        => delta != 0 && tryDesktopWheel is not null && router.CanUseDesktopWheel && isDesktopSurface(pointer)
            && tryDesktopWheel(new DesktopWheelInput(pointer, delta));
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private Run? current;
    private int running;
    private bool disposed;
    public bool IsRunning => Volatile.Read(ref running) != 0;

    public async Task<InputStartResult> StartAsync(GlobalInputOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.EmergencyHotkey);
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current is { } previous)
            {
                if (IsRunning) return new InputStartResult(true);
                await previous.Exited.Task.ConfigureAwait(false);
                current = null;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var run = new Run(this, sink, options);
            Volatile.Write(ref current, run);
            using var registration = cancellationToken.Register(run.RequestStop);
            run.Thread.Start();
            var result = await run.Started.Task.ConfigureAwait(false);
            if (!result.Started || cancellationToken.IsCancellationRequested)
            {
                run.RequestStop();
                await run.Exited.Task.ConfigureAwait(false);
                current = null;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { lifecycle.Release(); }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Volatile.Read(ref current)?.RequestStop();
        await lifecycle.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (current is { } run)
            {
                run.RequestStop();
                await run.Exited.Task.ConfigureAwait(false);
                current = null;
            }
        }
        finally { lifecycle.Release(); }
        cancellationToken.ThrowIfCancellationRequested();
    }

    public async ValueTask DisposeAsync()
    {
        Volatile.Read(ref current)?.RequestStop();
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            disposed = true;
            if (current is { } run)
            {
                run.RequestStop();
                await run.Exited.Task.ConfigureAwait(false);
                current = null;
            }
        }
        finally { lifecycle.Release(); }
    }

    private sealed class Run
    {
        private const uint StopMessage = 0x8001, HotkeyMessage = 0x0312, TimerMessage = 0x0113;
        private const int HotkeyId = 0x49DC;
        private static readonly uint[] ModifierKeys = [0xA4, 0xA5, 0xA2, 0xA3, 0xA0, 0xA1, 0x5B, 0x5C];
        private readonly WindowsGlobalInputSource owner;
        private readonly GlobalInputOptions options;
        private readonly PointerGestureRouter router;
        private readonly Native.HookProcedure mouseCallback, keyboardCallback;
        private uint threadId;
        private int stopRequested;
        private bool draining;
        private nuint drainTimer;
        private long drainDeadline;
        public Thread Thread { get; }
        public TaskCompletionSource<InputStartResult> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Run(WindowsGlobalInputSource owner, IComposerCommandSink sink, GlobalInputOptions options)
        {
            this.owner = owner;
            this.options = options;
            router = new PointerGestureRouter(sink);
            mouseCallback = MouseHook;
            keyboardCallback = KeyboardHook;
            Thread = new Thread(Execute) { IsBackground = true, Name = "IDC optional global input" };
        }

        public void RequestStop()
        {
            Interlocked.Exchange(ref stopRequested, 1);
            Volatile.Write(ref owner.running, 0);
            var id = Volatile.Read(ref threadId);
            if (id != 0) Native.PostThreadMessageW(id, StopMessage, 0, 0);
        }

        private void Execute()
        {
            nint mouseHook = 0, keyboardHook = 0, previousDpi = 0;
            var hotkeyRegistered = false;
            try
            {
                previousDpi = NativeMethods.SetThreadDpiAwarenessContext(-4);
                Native.PeekMessageW(out _, 0, 0, 0, 0);
                Volatile.Write(ref threadId, Native.GetCurrentThreadId());
                if (Volatile.Read(ref stopRequested) != 0) return;
                var key = options.EmergencyHotkey;
                hotkeyRegistered = Native.RegisterHotKey(0, HotkeyId, (uint)key.Modifiers | 0x4000, key.VirtualKey);
                if (!hotkeyRegistered) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Emergency hotkey registration failed.");
                var module = Native.GetModuleHandleW(null);
                mouseHook = Native.SetWindowsHookExW(14, mouseCallback, module, 0);
                if (mouseHook == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Mouse hook installation failed.");
                keyboardHook = Native.SetWindowsHookExW(13, keyboardCallback, module, 0);
                if (keyboardHook == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Keyboard hook installation failed.");
                router.Initialize(ModifierKeys.Where(IsDown).ToArray(), IsDown(0x04));
                if (Volatile.Read(ref stopRequested) != 0) return;
                Volatile.Write(ref owner.running, 1);
                Started.TrySetResult(new InputStartResult(true));
                while (true)
                {
                    if (drainDeadline != 0 && Environment.TickCount64 >= drainDeadline) break;
                    var result = Native.GetMessageW(out var message, 0, 0, 0);
                    if (result == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    if (result == 0) break;
                    if (message.Id == StopMessage)
                    {
                        if (!draining) { draining = true; router.Disable(); }
                        if (!router.OwnsMiddleSequence) break;
                        // Drain a real claimed Up for at most 300 ms, then fail open.
                        // Never invent synthetic release if physical Up arrives after the limit.
                        if (drainTimer == 0)
                        {
                            drainDeadline = Environment.TickCount64 + 300;
                            drainTimer = Native.SetTimer(0, 0, 300, 0);
                            if (drainTimer == 0) break;
                        }
                    }
                    else if (message.Id == TimerMessage && draining && message.WParam == drainTimer) break;
                    else if (message.Id == HotkeyMessage && message.WParam == HotkeyId && !draining) router.Recovery();
                    else { Native.TranslateMessage(ref message); Native.DispatchMessageW(ref message); }
                }
            }
            catch (Win32Exception exception)
            { Started.TrySetResult(new InputStartResult(false, exception.NativeErrorCode, exception.Message)); }
            catch (Exception exception)
            { Started.TrySetResult(new InputStartResult(false, null, exception.Message)); }
            finally
            {
                Volatile.Write(ref owner.running, 0);
                try { router.Disable(); } catch { /* Consumer failure cannot prevent cleanup. */ }
                if (drainTimer != 0) Native.KillTimer(0, drainTimer);
                if (keyboardHook != 0) Native.UnhookWindowsHookEx(keyboardHook);
                if (mouseHook != 0) Native.UnhookWindowsHookEx(mouseHook);
                if (hotkeyRegistered) Native.UnregisterHotKey(0, HotkeyId);
                if (previousDpi != 0) NativeMethods.SetThreadDpiAwarenessContext(previousDpi);
                Started.TrySetResult(new InputStartResult(false, null, "Input startup was stopped."));
                GC.KeepAlive(mouseCallback);
                GC.KeepAlive(keyboardCallback);
                Exited.TrySetResult();
            }
        }

        private nint MouseHook(int code, nuint wParam, nint lParam)
        {
            if (code < 0) return Native.CallNextHookEx(0, code, wParam, lParam);
            var kind = wParam switch { 0x0200 => PointerInputKind.Move, 0x0207 => PointerInputKind.MiddleDown,
                0x0208 => PointerInputKind.MiddleUp, _ => PointerInputKind.Other };
            var wasOwned = router.OwnsMiddleSequence;
            try
            {
                if (Volatile.Read(ref stopRequested) != 0 && !draining) { draining = true; router.Disable(); }
                var data = Marshal.PtrToStructure<Native.MouseData>(lParam);
                var pointer = new ScreenPoint(data.Point.X, data.Point.Y);
                if (wParam == 0x020A) // WM_MOUSEWHEEL: callback only enqueues bounded host work.
                {
                    var delta = unchecked((short)(data.Mouse >> 16));
                    if (TryRouteDesktopWheel(router, pointer, delta, owner.isDesktopSurface, owner.tryDesktopWheel)) return 1;
                    return Native.CallNextHookEx(0, code, wParam, lParam);
                }
                var capturedAt = NativeInputTimestamp.Expand(data.Time, Environment.TickCount64);
                var desktop = kind == PointerInputKind.MiddleDown && !draining && owner.isDesktopSurface(pointer);
                var swallow = router.HandlePointer(kind, pointer, capturedAt, desktop);
                if (draining && !router.OwnsMiddleSequence) Native.PostThreadMessageW(threadId, StopMessage, 0, 0);
                if (swallow) return 1;
            }
            catch
            {
                RequestStop();
                if (kind == PointerInputKind.MiddleUp && wasOwned) return 1;
            }
            return Native.CallNextHookEx(0, code, wParam, lParam);
        }

        private nint KeyboardHook(int code, nuint wParam, nint lParam)
        {
            if (code >= 0)
            {
                try
                {
                    var data = Marshal.PtrToStructure<Native.KeyboardData>(lParam);
                    var key = data.VirtualKey;
                    if (key == 0x10) key = data.ScanCode == 0x36 ? 0xA1u : 0xA0u;
                    else if (key == 0x11) key = (data.Flags & 1) != 0 ? 0xA3u : 0xA2u;
                    else if (key == 0x12) key = (data.Flags & 1) != 0 ? 0xA5u : 0xA4u;
                    if (wParam is 0x0100 or 0x0104) router.HandleKey(key, true);
                    else if (wParam is 0x0101 or 0x0105) router.HandleKey(key, false);
                }
                catch { RequestStop(); }
            }
            return Native.CallNextHookEx(0, code, wParam, lParam);
        }

        private static bool IsDown(uint key) => (Native.GetAsyncKeyState((int)key) & 0x8000) != 0;
    }
}
