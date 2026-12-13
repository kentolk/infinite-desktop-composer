using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class InertiaControllerTests
{
    internal static ComposerStateStore Store() => new(new(new(Guid.NewGuid(), "inertia tests"), new CameraState(new(0, 0), 1), []));

    internal static Guid Fling(ComposerController controller, double start = 1000)
    {
        var gesture = Guid.NewGuid();
        Assert.True(controller.Dispatch(new BeginPan(gesture, new(100, 100), start)).Applied);
        Assert.True(controller.Dispatch(new MovePan(gesture, new(120, 100), start + 20)).Applied);
        Assert.True(controller.Dispatch(new MovePan(gesture, new(140, 100), start + 40)).Applied);
        Assert.True(controller.Dispatch(new EndPan(gesture, new(160, 100), start + 60)).Applied);
        return gesture;
    }

    [Fact]
    public void TimedEndAtomicallyAppliesFinalPointerAndStartsFreshInertiaIdentity()
    {
        using var controller = new ComposerController(Store()); var gesture = Fling(controller);
        Assert.Equal(new VirtualPoint(-60, 0), controller.Snapshot.Session.Camera.Fallback.Position);
        Assert.Equal(ComposerMode.Inertia, controller.Snapshot.Mode);
        Assert.NotEqual(gesture, controller.Snapshot.OperationId); Assert.NotNull(controller.Snapshot.OperationId);
        var id = controller.Snapshot.OperationId!.Value;
        Assert.True(controller.Dispatch(new TickInertia(id, 1076)).Applied);
        Assert.InRange(controller.Snapshot.Session.Camera.Fallback.Position.X, -76, -74);
        Assert.Equal(0, controller.Snapshot.Session.Camera.Fallback.Position.Y);
    }

    [Fact]
    public void UntimedPanAndEqualTimeSamplesCannotInventInertia()
    {
        using var controller = new ComposerController(Store());
        var id = Guid.NewGuid(); controller.Dispatch(new BeginPan(id, new(0, 0)));
        controller.Dispatch(new EndPan(id, new(100, 0)));
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        var sameTime = Guid.NewGuid(); controller.Dispatch(new BeginPan(sameTime, new(0, 0), 1000));
        controller.Dispatch(new MovePan(sameTime, new(100, 0), 1000));
        controller.Dispatch(new EndPan(sameTime, new(200, 0), 1000));
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("recovery")]
    [InlineData("workspace")]
    [InlineData("new-pan")]
    public void NewOperationInvalidatesOldTicksAndCancelsToken(string action)
    {
        using var controller = new ComposerController(Store()); Fling(controller);
        var oldId = controller.Snapshot.OperationId!.Value; var token = controller.OperationToken;
        ComposerCommand command = action switch
        {
            "recovery" => new RequestRecovery(),
            "workspace" => new SwitchWorkspace(new(new(Guid.NewGuid(), "other"), new CameraState(new(200, 300), 1), [])),
            "new-pan" => new BeginPan(Guid.NewGuid(), new(20, 20), 1080),
            _ => new CancelInput(InputCancelReason.Escape)
        };
        Assert.True(controller.Dispatch(command).Applied); var before = controller.Snapshot;
        Assert.True(token.IsCancellationRequested);
        Assert.False(controller.Dispatch(new TickInertia(oldId, 1100)).Applied);
        Assert.False(controller.Dispatch(new EndInertia(oldId)).Applied);
        Assert.Same(before, controller.Snapshot);
    }

    [Fact]
    public void ContinuousOffsetsAreIndependentOfTickPartitionAndRetainSubpixels()
    {
        using var slow = new ComposerController(Store()); using var fast = new ComposerController(Store());
        Fling(slow); Fling(fast);
        var a = slow.Snapshot.OperationId!.Value; var b = fast.Snapshot.OperationId!.Value;
        for (var i = 1; i <= 60; i++) slow.Dispatch(new TickInertia(a, 1060 + i * (1000d / 60)));
        for (var i = 1; i <= 240; i++) fast.Dispatch(new TickInertia(b, 1060 + i * (1000d / 240)));
        Assert.Equal(slow.Snapshot.Session.Camera.Fallback.Position.X, fast.Snapshot.Session.Camera.Fallback.Position.X, 8);
        Assert.Equal(ComposerMode.Normal, slow.Snapshot.Mode); Assert.Equal(ComposerMode.Normal, fast.Snapshot.Mode);
        Assert.NotEqual(Math.Round(fast.Snapshot.Session.Camera.Fallback.Position.X), fast.Snapshot.Session.Camera.Fallback.Position.X);
    }

    [Fact]
    public void InvalidOrRepeatedTickDoesNotMoveAndLongStallStopsWithoutCatchup()
    {
        using var controller = new ComposerController(Store()); Fling(controller); var id = controller.Snapshot.OperationId!.Value;
        var before = controller.Snapshot;
        Assert.False(controller.Dispatch(new TickInertia(id, double.NaN)).Applied);
        Assert.False(controller.Dispatch(new TickInertia(id, 1050)).Applied);
        Assert.Same(before, controller.Snapshot);
        Assert.True(controller.Dispatch(new TickInertia(id, 1064)).Applied);
        before = controller.Snapshot;
        Assert.False(controller.Dispatch(new TickInertia(id, 1064)).Applied); Assert.Same(before, controller.Snapshot);
        Assert.True(controller.Dispatch(new TickInertia(id, 2064)).Applied);
        Assert.Equal(before.Session.Camera, controller.Snapshot.Session.Camera); Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
    }

    [Fact]
    public void ReentrantObserverCanRecoverBeforeAutomaticTickWithoutOldPublicationResuming()
    {
        var store = Store(); using var controller = new ComposerController(store);
        store.Changed += (_, value) => { if (value.Mode == ComposerMode.Inertia) controller.Dispatch(new RequestRecovery()); };
        Fling(controller);
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode); Assert.Null(controller.Snapshot.OperationId);
    }

    [Fact]
    public void SubThresholdTimedReleaseEndsNormallyInsteadOfLeavingAnInactiveInertiaMode()
    {
        using var controller = new ComposerController(Store()); var id = Guid.NewGuid();
        controller.Dispatch(new BeginPan(id, new(0, 0), 1000));
        controller.Dispatch(new MovePan(id, new(.2, 0), 1020));
        controller.Dispatch(new EndPan(id, new(.5, 0), 1100));
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.False(controller.IsInertiaRunning); Assert.Null(controller.Snapshot.OperationId);
    }
}
