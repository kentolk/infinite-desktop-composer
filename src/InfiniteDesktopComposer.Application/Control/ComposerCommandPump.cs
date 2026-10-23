using System.Threading.Channels;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Control;

/// <summary>A single asynchronous consumer; native producers only enqueue or atomically signal priority.</summary>
public sealed class ComposerCommandPump : IComposerCommandSink, IAsyncDisposable
{
    private sealed record Entry(long Generation, ComposerCommand Command);
    private sealed record Priority(long Generation, InputCancelReason? Cancellation, bool Recovery);
    private readonly ComposerController controller;
    private readonly Channel<Entry> commands;
    private readonly SemaphoreSlim wake = new(0, 1);
    private Priority priority = new(0, null, false);
    private long handledGeneration;
    private int stopped;

    public ComposerCommandPump(ComposerController controller, int capacity = 128)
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
    }

    public Task Completion { get; }

    public bool TryPost(ComposerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Volatile.Read(ref stopped) != 0) return false;
        if (command is CancelInput cancel) { RequestCancel(cancel.Reason); return true; }
        if (command is RequestRecovery) { RequestRecovery(); return true; }
        var signal = Volatile.Read(ref priority);
        // Admission is conservative: do not claim an OS Down when the current mode or
        // an already signalled Recovery cannot accept a gesture. A later signal still
        // invalidates this entry by generation; the router owns the matching Up.
        if (command is BeginPan && (controller.Snapshot.Mode is ComposerMode.Overview or ComposerMode.Recovery ||
            (signal.Recovery && signal.Generation > Volatile.Read(ref handledGeneration)))) return false;
        var generation = signal.Generation;
        if (commands.Writer.TryWrite(new(generation, command))) { Wake(); return true; }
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
                    controller.Dispatch(pending.Recovery ? new RequestRecovery()
                        : new CancelInput(pending.Cancellation ?? InputCancelReason.User));
                    Volatile.Write(ref handledGeneration, pending.Generation);
                    continue;
                }
                if (!commands.Reader.TryRead(out var entry)) break;
                // Check priority again after dequeue: a concurrent signal invalidates this item.
                if (entry.Generation != Volatile.Read(ref priority).Generation) continue;
                controller.Dispatch(entry.Command);
            }
            if (Volatile.Read(ref stopped) != 0 &&
                Volatile.Read(ref priority).Generation == Volatile.Read(ref handledGeneration) &&
                !commands.Reader.TryPeek(out _)) return;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref stopped, 1) == 0)
        {
            Signal(InputCancelReason.Shutdown, false);
            commands.Writer.TryComplete();
        }
        await Completion.ConfigureAwait(false);
    }
}
