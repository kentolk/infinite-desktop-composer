using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Motion;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class InertiaSettingsTests
{
    [Fact]
    public void DisabledInertiaEndsTimedPanWithoutInventingAnOperation()
    {
        using var controller = new ComposerController(InertiaControllerTests.Store());
        Assert.True(controller.Dispatch(new UpdateInertiaSettings(new(false))).Applied);
        InertiaControllerTests.Fling(controller);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.Null(controller.Snapshot.OperationId);
        Assert.Equal(new VirtualPoint(-60, 0), controller.Snapshot.Session.Camera.Fallback.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdatingSettingsCancelsCurrentInputAndRejectsStaleQueuedTicks(bool panning)
    {
        var store = InertiaControllerTests.Store(); using var controller = new ComposerController(store);
        if (panning) controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0), 1000));
        else InertiaControllerTests.Fling(controller);
        var old = controller.Snapshot; var token = controller.OperationToken;
        Assert.True(controller.Dispatch(new UpdateInertiaSettings(new(retentionPerFrame: .8))).Applied);
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.Equal(old.Session.Camera, controller.Snapshot.Session.Camera);
        Assert.True(controller.Snapshot.InputQueueEpoch > old.InputQueueEpoch);
        Assert.False(controller.Dispatch(new TickInertia(old.OperationId!.Value, 1100)).Applied);
        Assert.False(controller.Dispatch(new MovePan(old.OperationId.Value, new(300, 0), 1100)).Applied);
    }

    [Fact]
    public void SettingsCannotCancelRecoveryOrDirtyOverview()
    {
        using var controller = new ComposerController(InertiaControllerTests.Store());
        controller.Dispatch(new EnterOverview()); var overview = controller.Snapshot;
        Assert.False(controller.Dispatch(new UpdateInertiaSettings(new(false))).Applied);
        Assert.Same(overview, controller.Snapshot);
        controller.Dispatch(new RequestRecovery()); var recovery = controller.Snapshot;
        Assert.False(controller.Dispatch(new UpdateInertiaSettings(new(false))).Applied);
        Assert.Same(recovery, controller.Snapshot);
    }

    [Fact]
    public void CustomRetentionAndThresholdChangeTravelWhileDefaultsRetainExactMath()
    {
        var standard = new InertiaMotion(new(1, 0), 0);
        var explicitDefaults = new InertiaMotion(new(1, 0), 0, new());
        var shorter = new InertiaMotion(new(1, 0), 0, new(retentionPerFrame: .8, stopSpeed: .05));
        for (var time = 10; time <= 100; time += 10)
        {
            standard.TryAdvance(time, out var expected); explicitDefaults.TryAdvance(time, out var actual);
            shorter.TryAdvance(time, out var custom);
            Assert.Equal(expected, actual);
            Assert.True(custom!.OffsetX < expected!.OffsetX);
        }
    }
}
