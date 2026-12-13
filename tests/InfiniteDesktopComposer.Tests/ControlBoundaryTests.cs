using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class ControlBoundaryTests
{
    private static ComposerStateStore Store() => new(new(new(Guid.NewGuid(), "Boundary"), new CameraState(new(10, 20), 1), []));

    [Fact]
    public async Task Cancellation_callback_can_dispatch_on_another_thread_without_a_mutation_lock()
    {
        using var controller = new ComposerController(Store());
        controller.Dispatch(new BeginInertia(Guid.NewGuid()));
        var completed = false;
        Task<ComposerCommandResult>? nested = null;
        using var registration = controller.OperationToken.Register(() =>
        {
            nested = Task.Run(() => controller.Dispatch(new RequestRecovery()), TestContext.Current.CancellationToken);
            completed = nested.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        });
        controller.Dispatch(new CancelInput(InputCancelReason.User));
        Assert.NotNull(nested);
        await nested.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(completed);
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
    }

    [Fact]
    public async Task Observer_can_dispatch_on_another_thread_without_a_mutation_lock()
    {
        var store = Store();
        using var controller = new ComposerController(store);
        var completed = false;
        Task<ComposerCommandResult>? nested = null;
        store.Changed += (_, state) =>
        {
            if (state.Mode != ComposerMode.Panning) return;
            nested = Task.Run(() => controller.Dispatch(new RequestRecovery()), TestContext.Current.CancellationToken);
            completed = nested.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        };
        controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0)));
        Assert.NotNull(nested);
        await nested.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(completed);
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
    }

    [Fact]
    public void Completed_and_cancelled_identities_cannot_be_reused_to_resume_stale_events()
    {
        using var controller = new ComposerController(Store());
        var id = Guid.NewGuid();
        controller.Dispatch(new BeginInertia(id));
        var token = controller.OperationToken;
        Assert.False(controller.Dispatch(new EndInertia(Guid.NewGuid())).Applied);
        Assert.True(controller.Dispatch(new EndInertia(id)).Applied);
        Assert.True(token.IsCancellationRequested);
        Assert.False(controller.Dispatch(new BeginPan(id, new(0, 0))).Applied);
        var before = controller.Snapshot;
        Assert.False(controller.Dispatch(new BeginInertia(Guid.Empty)).Applied);
        Assert.False(controller.Dispatch(new CompleteRecovery()).Applied);
        Assert.Same(before, controller.Snapshot);
    }

    [Fact]
    public void Dispose_preserves_recovery_and_cancels_operation_without_allowing_reentry()
    {
        var store = Store();
        var controller = new ComposerController(store);
        controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0)));
        var token = controller.OperationToken;
        using var registration = token.Register(() => controller.Dispatch(new BeginInertia(Guid.NewGuid())));
        controller.Dispatch(new RequestRecovery());
        controller.Dispose();
        controller.Dispose();
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
        Assert.False(controller.Dispatch(new CompleteRecovery()).Applied);
    }
}
