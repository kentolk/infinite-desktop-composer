using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class ControlTests
{
    private static WorkspaceSession Session(ComposerMode mode = ComposerMode.Normal)
    {
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), "Test");
        return new(workspace, new CameraState(new(100, 200), 0.75),
            [new(Guid.NewGuid(), workspace.Id, new("editor"), new(new(20, 30), new(800, 600)),
                pinState: new(new(9, 8)))], mode);
    }

    [Fact]
    public void Absolute_pan_preserves_zoom_window_geometry_and_immutable_source()
    {
        var source = Session(ComposerMode.Inertia);
        var store = new ComposerStateStore(source);
        using var controller = new ComposerController(store);
        Assert.Equal(ComposerMode.Normal, store.Snapshot.Mode);
        var id = Guid.NewGuid();
        Assert.True(controller.Dispatch(new BeginPan(id, new(10, 20))).Applied);
        var token = controller.OperationToken;
        Assert.True(controller.Dispatch(new MovePan(id, new(25, 5))).Applied);
        Assert.Equal(new VirtualPoint(85, 215), controller.Snapshot.Session.Camera.Fallback.Position);
        Assert.True(controller.Dispatch(new EndPan(id, new(40, 50))).Applied);
        Assert.Equal(new VirtualPoint(70, 170), controller.Snapshot.Session.Camera.Fallback.Position);
        Assert.Equal(0.75, controller.Snapshot.Session.Camera.Fallback.Zoom);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.True(token.IsCancellationRequested);
        Assert.Same(source.Windows[0], controller.Snapshot.Session.Windows[0]);
        Assert.Equal(new VirtualPoint(100, 200), source.Camera.Fallback.Position);
    }

    [Fact]
    public void Replacement_and_workspace_switch_cancel_captured_tokens_and_reject_stale_ids()
    {
        using var controller = new ComposerController(new(Session()));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        controller.Dispatch(new BeginPan(first, new(0, 0)));
        var old = controller.OperationToken;
        controller.Dispatch(new BeginPan(second, new(1, 1)));
        Assert.True(old.IsCancellationRequested);
        Assert.Equal(InputCancelReason.NewOperation, controller.Snapshot.LastCancellation);
        Assert.False(controller.Dispatch(new EndPan(first, new(99, 99))).Applied);
        var active = controller.OperationToken;
        var target = Session(ComposerMode.Overview);
        controller.Dispatch(new SwitchWorkspace(target));
        Assert.True(active.IsCancellationRequested);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.Equal(target.Workspace, controller.Snapshot.Session.Workspace);
        Assert.False(controller.Dispatch(new MovePan(second, new(99, 99))).Applied);
    }

    [Fact]
    public void Overview_is_separate_draft_and_cancel_discards_it()
    {
        using var controller = new ComposerController(new(Session()));
        controller.Dispatch(new BeginInertia(Guid.NewGuid()));
        var token = controller.OperationToken;
        controller.Dispatch(new EnterOverview());
        Assert.True(token.IsCancellationRequested);
        var overview = controller.Snapshot;
        Assert.Equal(ComposerMode.Overview, overview.Mode);
        Assert.NotNull(overview.Draft);
        var changedDraft = overview.Draft.WithCamera(new CameraState(new(900, 800), 0.1));
        Assert.Equal(new VirtualPoint(100, 200), overview.Session.Camera.Fallback.Position);
        Assert.NotEqual(changedDraft.Layout.Camera, overview.Session.Camera);
        Assert.False(controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0))).Applied);
        Assert.False(controller.Dispatch(new BeginInertia(Guid.NewGuid())).Applied);
        controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        Assert.Null(controller.Snapshot.Draft);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
    }

    [Fact]
    public void Recovery_is_idempotent_blocks_operations_and_survives_escape()
    {
        using var controller = new ComposerController(new(Session()));
        var id = Guid.NewGuid();
        controller.Dispatch(new BeginPan(id, new(0, 0)));
        var token = controller.OperationToken;
        controller.Dispatch(new RequestRecovery());
        var recovery = controller.Snapshot;
        Assert.True(token.IsCancellationRequested);
        controller.Dispatch(new RequestRecovery());
        Assert.Same(recovery, controller.Snapshot);
        controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
        Assert.False(controller.Dispatch(new SwitchWorkspace(Session())).Applied);
        Assert.False(controller.Dispatch(new EnterOverview()).Applied);
        Assert.False(controller.Dispatch(new BeginInertia(Guid.NewGuid())).Applied);
        controller.Dispatch(new CompleteRecovery());
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.False(controller.Dispatch(new MovePan(id, new(1, 1))).Applied);
    }

    [Fact]
    public void Derived_overflow_rejects_without_partial_commit()
    {
        using var controller = new ComposerController(new(Session()));
        var id = Guid.NewGuid();
        controller.Dispatch(new BeginPan(id, new(-double.MaxValue, 0)));
        var before = controller.Snapshot;
        Assert.False(controller.Dispatch(new MovePan(id, new(double.MaxValue, 0))).Applied);
        Assert.Same(before, controller.Snapshot);
        Assert.False(controller.Dispatch(new EndPan(id, new(double.MaxValue, 0))).Applied);
        Assert.Same(before, controller.Snapshot);
    }

    [Fact]
    public void Throwing_and_reentrant_cancellation_callbacks_cannot_overwrite_newer_state()
    {
        using var controller = new ComposerController(new(Session()));
        controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0)));
        var nextId = Guid.NewGuid();
        using var callback = controller.OperationToken.Register(() =>
        {
            controller.Dispatch(new RequestRecovery());
            throw new InvalidOperationException("Bad cancellation callback");
        });
        controller.Dispatch(new BeginPan(nextId, new(0, 0)));
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
        Assert.False(controller.Dispatch(new MovePan(nextId, new(1, 1))).Applied);
        Assert.True(controller.OperationToken.IsCancellationRequested);
    }

    [Fact]
    public void Observer_failures_and_reentry_preserve_committed_state_with_versioned_notifications()
    {
        var store = new ComposerStateStore(Session());
        using var controller = new ComposerController(store);
        var versions = new List<long>();
        store.Changed += (_, _) => throw new InvalidOperationException("Bad observer");
        store.Changed += (_, snapshot) =>
        {
            if (snapshot.Mode == ComposerMode.Panning) controller.Dispatch(new RequestRecovery());
        };
        store.Changed += (_, snapshot) => versions.Add(snapshot.Version);
        controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0)));
        Assert.Equal(ComposerMode.Recovery, store.Snapshot.Mode);
        Assert.Equal(2, versions.Count);
        Assert.Equal(store.Snapshot.Version, versions.Max());
        Assert.True(versions[0] > versions[1]);
    }
}
