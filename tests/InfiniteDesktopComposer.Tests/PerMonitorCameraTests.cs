using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class PerMonitorCameraTests
{
    private static WorkspaceSession Session()
    {
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), "Test");
        return new(workspace, new CameraState(new(100, 200), 0.75), []);
    }

    private static ComposerController Controller(Func<ScreenPoint, string?> resolver) =>
        new(new ComposerStateStore(Session()), resolver);

    [Fact]
    public void Pan_moves_only_the_resolved_monitor_camera()
    {
        using var controller = Controller(pointer => pointer.X < 1000 ? "monitor-A" : "monitor-B");
        var id = Guid.NewGuid();
        Assert.True(controller.Dispatch(new BeginPan(id, new(100, 100))).Applied);
        Assert.True(controller.Dispatch(new MovePan(id, new(300, 100))).Applied);
        Assert.True(controller.Dispatch(new EndPan(id, new(300, 100))).Applied);
        var cameras = controller.Snapshot.Session.Camera;
        Assert.Equal(new VirtualPoint(-100, 200), cameras["monitor-A"].Position);
        Assert.Equal(0.75, cameras["monitor-A"].Zoom);
        Assert.Equal(new VirtualPoint(100, 200), cameras["monitor-B"].Position);
        Assert.Equal(new VirtualPoint(100, 200), cameras.Fallback.Position);
        Assert.Equal(0.75, cameras.Fallback.Zoom);
    }

    [Fact]
    public void Pan_without_resolver_moves_the_fallback_camera()
    {
        using var controller = Controller(_ => null);
        var id = Guid.NewGuid();
        controller.Dispatch(new BeginPan(id, new(100, 100)));
        controller.Dispatch(new EndPan(id, new(300, 100)));
        var cameras = controller.Snapshot.Session.Camera;
        Assert.Equal(new VirtualPoint(-100, 200), cameras.Fallback.Position);
        Assert.Empty(cameras.Entries);
    }

    [Fact]
    public void Wheel_zoom_targets_only_the_monitor_under_the_pointer()
    {
        using var controller = Controller(pointer => pointer.X < 1000 ? "monitor-A" : "monitor-B");
        Assert.True(controller.Dispatch(new ZoomMonitorCamera(new(100, 100), -120)).Applied);
        var cameras = controller.Snapshot.Session.Camera;
        Assert.Equal(0.625, cameras["monitor-A"].Zoom, 9);
        Assert.Equal(new VirtualPoint(100, 200), cameras["monitor-B"].Position);
        Assert.Equal(0.75, cameras.Fallback.Zoom);
        Assert.Equal(new VirtualPoint(100, 200), cameras.Fallback.Position);
    }

    [Fact]
    public void Navigate_camera_updates_only_the_target_monitor()
    {
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), "Test");
        var window = new WindowPlacement(Guid.NewGuid(), workspace.Id, new("editor"), new(new(20, 30), new(800, 600)));
        var store = new ComposerStateStore(new WorkspaceSession(workspace, new CameraState(new(100, 200), 1), [window]));
        using var controller = new ComposerController(store);
        var target = new CameraState(new(500, 600), 1);
        Assert.True(controller.Dispatch(new NavigateCamera(controller.Snapshot.Version, workspace.Id, window.Id, target, "monitor-A")).Applied);
        var cameras = controller.Snapshot.Session.Camera;
        Assert.Equal(target, cameras["monitor-A"]);
        Assert.Equal(new VirtualPoint(100, 200), cameras["monitor-B"].Position);
        Assert.Equal(new VirtualPoint(100, 200), cameras.Fallback.Position);
    }

    [Fact]
    public void Navigate_canvas_camera_resets_every_monitor_to_the_target()
    {
        using var controller = Controller(pointer => pointer.X < 1000 ? "monitor-A" : "monitor-B");
        var id = Guid.NewGuid();
        controller.Dispatch(new BeginPan(id, new(100, 100)));
        controller.Dispatch(new EndPan(id, new(200, 100)));
        Assert.NotEqual(controller.Snapshot.Session.Camera.Fallback.Position, controller.Snapshot.Session.Camera["monitor-A"].Position);
        var target = new CameraState(new(0, 0), 1);
        Assert.True(controller.Dispatch(new NavigateCanvasCamera(controller.Snapshot.Version, controller.Snapshot.Session.Workspace.Id, target)).Applied);
        var cameras = controller.Snapshot.Session.Camera;
        Assert.Equal(target, cameras["monitor-A"]);
        Assert.Equal(target, cameras["monitor-B"]);
        Assert.Equal(target, cameras.Fallback);
    }
}