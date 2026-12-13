using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class ControlPumpTests
{
    private static ComposerStateStore Store() => new(new(new(Guid.NewGuid(), "Pump"), new CameraState(new(0, 0), 1), []));
    private static TaskCompletionSource<ComposerSnapshot> Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task Full_queue_rejects_begin_and_failed_end_cancels_out_of_band_and_discards_stale_begin()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var entered = Completion();
        var cancelled = Completion();
        using var release = new ManualResetEventSlim();
        store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Panning)
            {
                entered.TrySetResult(state);
                Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "Worker release timed out");
            }
            if (state.LastCancellation == InputCancelReason.QueueOverflow) cancelled.TrySetResult(state);
        };
        await using var pump = new ComposerCommandPump(controller, 1);
        try
        {
            var id = Guid.NewGuid();
            Assert.True(pump.TryPost(new BeginPan(id, new(0, 0))));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var token = controller.OperationToken;
            Assert.True(pump.TryPost(new BeginPan(Guid.NewGuid(), new(5, 5))));
            Assert.False(pump.TryPost(new BeginPan(Guid.NewGuid(), new(6, 6))));
            Assert.False(pump.TryPost(new EndPan(id, new(10, 10))));
            release.Set();
            var state = await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(ComposerMode.Normal, state.Mode);
            Assert.True(token.IsCancellationRequested);
            await pump.DisposeAsync();
            Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
            Assert.Equal(new VirtualPoint(0, 0), controller.Snapshot.Session.Camera.Fallback.Position);
        }
        finally { release.Set(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recovery_has_priority_over_full_backlog_and_cancel_in_either_order(bool recoveryFirst)
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var entered = Completion();
        var recovered = Completion();
        using var release = new ManualResetEventSlim();
        store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Panning)
            {
                entered.TrySetResult(state);
                release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }
            if (state.Mode == ComposerMode.Recovery) recovered.TrySetResult(state);
        };
        await using var pump = new ComposerCommandPump(controller, 1);
        try
        {
            var id = Guid.NewGuid();
            pump.TryPost(new BeginPan(id, new(0, 0)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var token = controller.OperationToken;
            Assert.True(pump.TryPost(new MovePan(id, new(500, 500))));
            if (recoveryFirst) { pump.RequestRecovery(); pump.RequestCancel(InputCancelReason.Escape); }
            else { pump.RequestCancel(InputCancelReason.Escape); pump.RequestRecovery(); }
            release.Set();
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(token.IsCancellationRequested);
            await pump.DisposeAsync();
            Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
            Assert.Equal(new VirtualPoint(0, 0), controller.Snapshot.Session.Camera.Fallback.Position);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Pump_dispatches_off_producer_thread_and_keeps_post_priority_commands()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var completed = Completion();
        using var gate = new ManualResetEventSlim();
        var entered = Completion();
        var producerThread = Environment.CurrentManagedThreadId;
        int observedThread = 0;
        store.Changed += (_, state) =>
        {
            observedThread = Environment.CurrentManagedThreadId;
            if (state.Mode == ComposerMode.Panning)
            {
                entered.TrySetResult(state);
                gate.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }
            if (state.Mode == ComposerMode.Normal && state.Version >= 3) completed.TrySetResult(state);
        };
        await using var pump = new ComposerCommandPump(controller, 2);
        try
        {
            pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.NotEqual(producerThread, observedThread);
            pump.RequestRecovery();
            Assert.True(pump.TryPost(new CompleteRecovery()));
            gate.Set();
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        }
        finally { gate.Set(); }
    }

    [Fact]
    public async Task Reentrant_priority_from_cancel_callback_invalidates_newly_queued_gesture()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var entered = Completion();
        var recovered = Completion();
        using var release = new ManualResetEventSlim();
        store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Panning)
            {
                entered.TrySetResult(state);
                release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }
            if (state.Mode == ComposerMode.Recovery) recovered.TrySetResult(state);
        };
        await using var pump = new ComposerCommandPump(controller, 2);
        try
        {
            pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            using var callback = controller.OperationToken.Register(() => pump.RequestRecovery());
            pump.RequestCancel(InputCancelReason.User);
            Assert.True(pump.TryPost(new BeginPan(Guid.NewGuid(), new(5, 5))));
            release.Set();
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await pump.DisposeAsync();
            Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Dispose_cancels_active_operation_and_refuses_future_input()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var entered = Completion();
        store.Changed += (_, state) => { if (state.Mode == ComposerMode.Panning) entered.TrySetResult(state); };
        var pump = new ComposerCommandPump(controller);
        pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var token = controller.OperationToken;
        await pump.DisposeAsync();
        await pump.DisposeAsync();
        Assert.True(pump.Completion.IsCompletedSuccessfully);
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(InputCancelReason.Shutdown, controller.Snapshot.LastCancellation);
        Assert.False(pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0))));
    }
}
