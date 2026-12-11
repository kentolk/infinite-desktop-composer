using System.Threading.Channels;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Control;

/// <summary>A single asynchronous consumer; native producers only enqueue or atomically signal priority.</summary>
public sealed class ComposerCommandPump : IComposerCommandSink, IAsyncDisposable
{
    private sealed record Entry(long Generation, long QueueEpoch, ComposerCommand Command);
    private sealed record Priority(long Generation, InputCancelReason? Cancellation, bool Recovery);
    private readonly ComposerController controller;
    private readonly Channel<Entry> commands;
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly CancellationTokenSource tickerStop = new();
    private readonly Task ticker;
    private Entry? latestTick;
    private Priority priority = new(0, null, false);
    private long handledGeneration;
    private int stopped;

    public ComposerCommandPump(ComposerController controller, int capacity = 128, bool enableAutomaticInertia = true)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.controller = controller;
        commands = Channel.CreateBounded<Entry>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
            SingleReader = true,
            SingleWriter = false
        });
        Completion = Task.Run(RunAsync);
        ticker = enableAutomaticInertia ? Task.Run(TickLoopAsync) : Task.CompletedTask;
    }

    public Task Completion { get; }

    public bool TryPost(ComposerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Volatile.Read(ref stopped) != 0) return false;
        if (command is CancelInput cancel) { RequestCancel(cancel.Reason); return true; }
        if (command is RequestRecovery) { RequestRecovery(); return true; }
        var admission = controller.Snapshot;
        var signal = Volatile.Read(ref priority);
        // Admission is conservative: do not claim an OS Down when the current mode or
        // an already signalled Recovery cannot accept a gesture. A later signal still
        // invalidates this entry by generation; the router owns the matching Up.
        if (command is BeginPan && (admission.Mode is ComposerMode.Overview or ComposerMode.Recovery ||
            (signal.Recovery && signal.Generation > Volatile.Read(ref handledGeneration)))) return false;
        var generation = signal.Generation;
        if (command is TickInertia)
        {
            Interlocked.Exchange(ref latestTick, new Entry(generation, admission.InputQueueEpoch, command));
            Wake(); return true;
        }
        if (commands.Writer.TryWrite(new(generation, admission.InputQueueEpoch, command))) { Wake(); return true; }
        // Losing a final edge must never leave a gesture running indefinitely.
        if (command is EndPan or EndInertia) RequestCancel(InputCancelReason.QueueOverflow);
        return false;
    }

    public void RequestCancel(InputCancelReason reason)
    {
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        if (Volatile.Read(ref stopped) == 0) Signal(reason, false);
    }

    public void RequestRecovery()
    {
        if (Volatile.Read(ref stopped) == 0) Signal(null, true);
    }

    private void Signal(InputCancelReason? reason, bool recovery)
    {
        Priority before;
        Priority after;
        do
        {
            before = Volatile.Read(ref priority);
            var stillPending = before.Generation > Volatile.Read(ref handledGeneration);
            after = new(before.Generation + 1, reason,
                recovery || (stillPending && before.Recovery));
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref priority, after, before), before));
        Wake();
    }

    private void Wake()
    {
        try { wake.Release(); }
        catch (SemaphoreFullException) { /* A wakeup is already pending. */ }
    }

    private async Task RunAsync()
    {
        while (true)
        {
            await wake.WaitAsync().ConfigureAwait(false);
            while (true)
            {
                var pending = Volatile.Read(ref priority);
                if (pending.Generation > Volatile.Read(ref handledGeneration))
                {
                    // Free stale backlog before notifying cancellation observers. Entries posted
                    // after the signal retain the new generation and remain eligible for processing.
                    while (commands.Reader.TryPeek(out var stale) && stale.Generation < pending.Generation)
                        commands.Reader.TryRead(out _);
                    controller.DispatchQueued(pending.Recovery ? new RequestRecovery()
                        : new CancelInput(pending.Cancellation ?? InputCancelReason.User));
                    Volatile.Write(ref handledGeneration, pending.Generation);
                    continue;
                }
                if (!commands.Reader.TryRead(out var entry))
                {
                    // Ticks have a single latest slot. Input and priority always get first admission.
                    entry = Interlocked.Exchange(ref latestTick, null);
                    if (entry is null) break;
                }
                // Check priority again after dequeue: a concurrent signal invalidates this item.
                if (entry.Generation != Volatile.Read(ref priority).Generation) continue;
                controller.DispatchQueued(entry.Command, entry.QueueEpoch);
            }
            if (Volatile.Read(ref stopped) != 0 &&
                Volatile.Read(ref priority).Generation == Volatile.Read(ref handledGeneration) &&
                !commands.Reader.TryPeek(out _)) return;
        }
    }

    private static readonly TimeSpan InertiaTickInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(100);

    private async Task TickLoopAsync()
    {
        try
        {
            // A background app must not wake the CPU at frame rate while idle. The timer is
            // recreated on mode transitions: 16 ms only while inertia actually runs, 100 ms idle.
            // Inertia physics is time-based, so a slow first tick only delays the start.
            var interval = IdlePollInterval;
            while (true)
            {
                using var timer = new PeriodicTimer(interval);
                while (await timer.WaitForNextTickAsync(tickerStop.Token).ConfigureAwait(false))
                {
                    var live = controller.Snapshot;
                    var inertiaActive = live.Mode == ComposerMode.Inertia && live.OperationId is not null && controller.IsInertiaRunning;
                    if (inertiaActive && live.OperationId is { } id) TryPost(new TickInertia(id, Environment.TickCount64));
                    var desired = inertiaActive ? InertiaTickInterval : IdlePollInterval;
                    if (desired != interval) { interval = desired; break; }
                }
            }
        }
        catch (OperationCanceledException) when (tickerStop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref stopped, 1) == 0)
        {
            tickerStop.Cancel();
            Signal(InputCancelReason.Shutdown, false);
            commands.Writer.TryComplete();
        }
        await ticker.ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }
}
