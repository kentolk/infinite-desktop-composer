using System.ComponentModel;
using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Management;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Management;

/// <summary>Out-of-context WinEvents invalidate one bounded signal; no HWND probe or movement runs in callbacks.</summary>
public sealed class WindowsWindowEventSource : IWindowLifecycleSource
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private Run? current;
    private bool disposed;
    public event EventHandler? Invalidated;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current is not null) return;
            cancellationToken.ThrowIfCancellationRequested();
            var run = new Run(this);
            current = run;
            using var registration = cancellationToken.Register(run.RequestStop);
            run.Thread.Start();
            try
            {
                await run.Started.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                run.RequestStop();
                await run.Exited.Task.ConfigureAwait(false);
                current = null;
                throw;
            }
        }
        finally { lifecycle.Release(); }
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
            Invalidated = null;
        }
        finally { lifecycle.Release(); }
    }

    private void Publish()
    {
        // One consumer must not tear down the native message loop or prevent other consumers.
        var handlers = Invalidated;
        if (handlers is null) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
            try { handler(this, EventArgs.Empty); } catch { }
    }

    private sealed class Run
    {
        private const uint StopMessage = 0x8006, TimerMessage = 0x0113;
        private const long BackstopMilliseconds = 1000;
        private readonly WindowsWindowEventSource owner;
        private readonly LifecycleNativeMethods.EventProcedure callback;
        private readonly List<nint> hooks = [];
        private uint threadId;
        private int stopped, dirty;
        private nuint timer;
        private long lastPublish;
        internal Thread Thread { get; }
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Run(WindowsWindowEventSource owner)
        {
            this.owner = owner;
            callback = OnEvent;
            Thread = new Thread(Execute) { IsBackground = true, Name = "IDC window lifecycle events" };
            Thread.SetApartmentState(ApartmentState.STA);
        }

        internal void RequestStop()
        {
            Interlocked.Exchange(ref stopped, 1);
            var id = Volatile.Read(ref threadId);
            if (id != 0) LifecycleNativeMethods.PostThreadMessageW(id, StopMessage, 0, 0);
        }

        private void OnEvent(nint hook, uint kind, nint window, int objectId, int childId, uint eventThread, uint time)
        {
            if (Volatile.Read(ref stopped) != 0 || window == 0) return;
            if (kind >= 0x8000 && (objectId != 0 || childId != 0)) return;
            if (kind is 0x000A or 0x000B or 0x0016 or 0x0017 or 0x8000 or 0x8001 or 0x8002 or 0x8003 or 0x800A or 0x800B)
                Interlocked.Exchange(ref dirty, 1);
        }

        private void Execute()
        {
            // Keep the delegate rooted for the complete native hook lifetime.
            var root = GCHandle.Alloc(callback);
            try
            {
                LifecycleNativeMethods.PeekMessageW(out _, 0, 0, 0, 0);
                Volatile.Write(ref threadId, LifecycleNativeMethods.GetCurrentThreadId());
                if (Volatile.Read(ref stopped) != 0) { Started.TrySetCanceled(); return; }
                AddHook(0x000A, 0x000B);
                AddHook(0x0016, 0x0017);
                AddHook(0x8000, 0x800B);
                timer = LifecycleNativeMethods.SetTimer(0, 0, 50, 0);
                if (timer == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Lifecycle timer installation failed.");
                lastPublish = Environment.TickCount64;
                Started.TrySetResult();
                while (Volatile.Read(ref stopped) == 0)
                {
                    var result = LifecycleNativeMethods.GetMessageW(out var message, 0, 0, 0);
                    if (result == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    if (result == 0 || message.Id == StopMessage) break;
                    if (message.Id == TimerMessage && message.WParam == timer)
                    {
                        var now = Environment.TickCount64;
                        if (Volatile.Read(ref stopped) == 0 && now - lastPublish >= 50 &&
                            (Volatile.Read(ref dirty) != 0 || now - lastPublish >= BackstopMilliseconds))
                        {
                            Interlocked.Exchange(ref dirty, 0);
                            lastPublish = now;
                            owner.Publish();
                        }
                    }
                    else { LifecycleNativeMethods.TranslateMessage(ref message); LifecycleNativeMethods.DispatchMessageW(ref message); }
                }
            }
            catch (Exception error) { Started.TrySetException(error); }
            finally
            {
                Interlocked.Exchange(ref stopped, 1);
                if (timer != 0) LifecycleNativeMethods.KillTimer(0, timer);
                foreach (var hook in hooks) LifecycleNativeMethods.UnhookWinEvent(hook);
                root.Free();
                Started.TrySetCanceled();
                Exited.TrySetResult();
            }
        }

        private void AddHook(uint minimum, uint maximum)
        {
            var hook = LifecycleNativeMethods.SetWinEventHook(minimum, maximum, 0, callback, 0, 0, 0);
            if (hook == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Window lifecycle hook installation failed.");
            hooks.Add(hook);
        }
    }
}
