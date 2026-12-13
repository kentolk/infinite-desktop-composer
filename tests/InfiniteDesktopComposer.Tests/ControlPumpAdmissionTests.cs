using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class ControlPumpAdmissionTests
{
    private static ComposerStateStore Store() => new(new(new(Guid.NewGuid(), "Admission"), new CameraState(new(0, 0), 1), []));

    [Theory]
    [InlineData(ComposerMode.Recovery)]
    [InlineData(ComposerMode.Overview)]
    public async Task Begin_refuses_blocked_mode_so_input_can_pass_the_down_edge_to_windows(ComposerMode mode)
    {
        using var controller = new ComposerController(Store());
        controller.Dispatch(mode == ComposerMode.Recovery ? new RequestRecovery() : new EnterOverview());
        await using var pump = new ComposerCommandPump(controller);
        Assert.False(pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0))));
    }

    [Fact]
    public async Task Begin_refuses_pending_recovery_before_worker_can_commit_recovery()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.Changed += (_, state) =>
        {
            if (state.Mode != ComposerMode.Panning) return;
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        };
        await using var pump = new ComposerCommandPump(controller);
        try
        {
            pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            pump.RequestRecovery();
            Assert.False(pump.TryPost(new BeginPan(Guid.NewGuid(), new(0, 0))));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Full_queue_losing_inertia_end_also_signals_cancellation()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<ComposerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Inertia)
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }
            if (state.LastCancellation == InputCancelReason.QueueOverflow) cancelled.TrySetResult(state);
        };
        await using var pump = new ComposerCommandPump(controller, 1);
        try
        {
            var id = Guid.NewGuid();
            pump.TryPost(new BeginInertia(id));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(pump.TryPost(new EnterOverview()));
            Assert.False(pump.TryPost(new EndInertia(id)));
            release.Set();
            var state = await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(ComposerMode.Normal, state.Mode);
        }
        finally { release.Set(); }
    }
}
