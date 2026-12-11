using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Restoration;

public sealed class WindowsRuntimeWindowSource(IWindowCatalog? catalog = null, DiagnosticOptions? options = null) : IRuntimeWindowSource, IAsyncDisposable
{
    private readonly IWindowCatalog catalog = catalog ?? new WindowsWindowCatalog();
    private readonly DiagnosticOptions options = options ?? new(Environment.ProcessId);
    private readonly SemaphoreSlim readGate = new(1, 1);
    private readonly object tokenGate = new();
    private readonly Dictionary<nint, Token> tokens = [];
    private EventRun? events;
    private bool disposed;
    private sealed record Token(int ProcessId, long ProcessStart, uint ThreadId, string ClassName, Guid Id);

    public async Task<IReadOnlyList<RuntimeWindow>> ReadAsync(CancellationToken cancellationToken)
    {
        await readGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // A watcher that died from a hook failure is replaced so discovery can recover.
            // An explicitly stopped watcher stays stopped: that fail-closed state is a tested contract.
            if (events is not { } watcher || watcher.Faulted) { events = new(this); events.Thread.Start(); }
            await events.Started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (events.Exited.Task.IsCompleted) throw new WindowMatchIndeterminateException("Runtime lifetime observation is unavailable.");
            var snapshot = await Task.Run(() => catalog.Scan(options, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (events.Exited.Task.IsCompleted) throw new WindowMatchIndeterminateException("Runtime lifetime observation stopped during discovery.");
            if (snapshot.Failures.Any(failure => failure.Operation == "EnumWindows" ||
                failure.Operation is "ReadWindow" or "GetWindowThreadProcessId" or "RevalidateWindow" &&
                    (failure.Handle is not { } failedHandle || NativeMethods.IsWindow(failedHandle))))
                throw new WindowMatchIndeterminateException("Window enumeration or identity discovery is incomplete; absence cannot be established.");
            var unreadableTitles = snapshot.Failures.Where(failure => failure.Operation is "GetWindowTextW" or "GetWindowTextLengthW")
                .Where(failure => failure.Handle is not null).Select(failure => failure.Handle!.Value).ToHashSet();
            var processes = new Dictionary<int, (long Start, string? Name)>();
            var result = new List<RuntimeWindow>();
            var seen = new HashSet<nint>();
            foreach (var item in snapshot.Windows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var facts = item.Facts;
                var thread = NativeMethods.GetWindowThreadProcessId(facts.Handle, out var process);
                if (facts.Handle == 0 || facts.ProcessId <= 0 || thread == 0 || process != facts.ProcessId || !NativeMethods.IsWindow(facts.Handle)) continue;
                if (!processes.TryGetValue(facts.ProcessId, out var lifetime))
                {
                    try
                    {
                        using var current = Process.GetProcessById(facts.ProcessId);
                        lifetime = (current.StartTime.ToUniversalTime().ToFileTimeUtc(), string.IsNullOrWhiteSpace(facts.ProcessName) ? current.ProcessName : facts.ProcessName);
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
                    { lifetime = (0, string.IsNullOrWhiteSpace(facts.ProcessName) ? null : facts.ProcessName); }
                    processes[facts.ProcessId] = lifetime;
                }
                var name = string.IsNullOrWhiteSpace(facts.ProcessName) ? lifetime.Name ?? WindowMatchingService.UnknownProcessName : facts.ProcessName;
                var windowClass = string.IsNullOrWhiteSpace(facts.ClassName) ? null : facts.ClassName;
                Guid id;
                lock (tokenGate)
                {
                    if (lifetime.Start > 0 && tokens.TryGetValue(facts.Handle, out var token) && token.ProcessId == facts.ProcessId &&
                        token.ProcessStart == lifetime.Start && token.ThreadId == thread && token.ClassName == facts.ClassName) id = token.Id;
                    else
                    {
                        id = Guid.NewGuid();
                        if (lifetime.Start > 0) tokens[facts.Handle] = new(facts.ProcessId, lifetime.Start, thread, facts.ClassName, id);
                    }
                }
                if (!NativeMethods.IsWindow(facts.Handle) || NativeMethods.GetWindowThreadProcessId(facts.Handle, out var finalProcess) != thread || finalProcess != process)
                { InvalidateWindowLifetime(facts.Handle); continue; }
                seen.Add(facts.Handle);
                // Classification remains enrollment's responsibility. A readable but ineligible
                // matching window must prevent the launcher from treating it as absent.
                result.Add(new(id, facts.Handle, facts.ProcessId, name,
                    string.IsNullOrWhiteSpace(facts.ExecutablePath) ? null : facts.ExecutablePath, windowClass, facts.Title,
                    isTitleKnown: !unreadableTitles.Contains(facts.Handle)));
            }
            lock (tokenGate)
                foreach (var missing in tokens.Keys.Where(handle => !seen.Contains(handle)).ToArray()) tokens.Remove(missing);
            return result.AsReadOnly();
        }
        finally { readGate.Release(); }
    }

    internal void InvalidateWindowLifetime(nint handle) { lock (tokenGate) tokens.Remove(handle); }

    internal Task StopLifetimeWatchingAsync()
    {
        if (events is not { } current) return Task.CompletedTask;
        current.RequestStop();
        return current.Exited.Task;
    }

    public async ValueTask DisposeAsync()
    {
        await readGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            disposed = true;
            await StopLifetimeWatchingAsync().ConfigureAwait(false);
            lock (tokenGate) tokens.Clear();
        }
        finally { readGate.Release(); }
    }

    private sealed class EventRun
    {
        private const uint StopMessage = 0x8009;
        private readonly WindowsRuntimeWindowSource owner;
        private readonly LifecycleNativeMethods.EventProcedure callback;
        private int stopped;
        private int faulted;
        private uint threadId;
        internal bool Faulted => Volatile.Read(ref faulted) != 0;
        internal Thread Thread { get; }
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal EventRun(WindowsRuntimeWindowSource owner)
        {
            this.owner = owner;
            callback = (_, kind, window, objectId, childId, _, _) =>
            {
                if (window != 0 && objectId == 0 && childId == 0 && kind is 0x8000 or 0x8001) owner.InvalidateWindowLifetime(window);
            };
            Thread = new(Execute) { IsBackground = true, Name = "IDC runtime window lifetimes" };
            Thread.SetApartmentState(ApartmentState.STA);
        }
        internal void RequestStop()
        {
            Interlocked.Exchange(ref stopped, 1);
            var id = Volatile.Read(ref threadId);
            if (id != 0) LifecycleNativeMethods.PostThreadMessageW(id, StopMessage, 0, 0);
        }
        private void Execute()
        {
            nint hook = 0;
            var root = GCHandle.Alloc(callback);
            try
            {
                LifecycleNativeMethods.PeekMessageW(out _, 0, 0, 0, 0);
                Volatile.Write(ref threadId, LifecycleNativeMethods.GetCurrentThreadId());
                if (Volatile.Read(ref stopped) != 0) { Started.TrySetCanceled(); return; }
                hook = LifecycleNativeMethods.SetWinEventHook(0x8000, 0x8001, 0, callback, 0, 0, 0);
                if (hook == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Runtime window lifetime hook installation failed.");
                Started.TrySetResult();
                while (Volatile.Read(ref stopped) == 0)
                {
                    var status = LifecycleNativeMethods.GetMessageW(out var message, 0, 0, 0);
                    if (status < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    if (status == 0 || message.Id == StopMessage) break;
                    LifecycleNativeMethods.TranslateMessage(ref message); LifecycleNativeMethods.DispatchMessageW(ref message);
                }
            }
            catch (Exception error) { Interlocked.Exchange(ref faulted, 1); Started.TrySetException(error); }
            finally
            {
                if (hook != 0) LifecycleNativeMethods.UnhookWinEvent(hook);
                root.Free(); Started.TrySetCanceled(); Exited.TrySetResult();
            }
        }
    }
}
