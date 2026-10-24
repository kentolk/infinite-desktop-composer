using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;
using static InfiniteDesktopComposer.Tests.ProjectionTests;
namespace InfiniteDesktopComposer.Tests;
public class PinGeometryTests
{

    [Fact]
    public void PinAndCurrentCameraUnpinPreserveScreenAndIdentity()
    {
        var profile = new LaunchProfile(Guid.NewGuid(), "test.exe", isEnabled: true);
        var original = Window(300, 50).WithState(SavedWindowState.Maximized).WithAutoLaunch(false).WithLaunchProfile(profile);
        var otherWindow = Window(300, 50);
        Assert.True(WindowPinningGeometry.TryPin(original, Camera(200, 10, .1), "missing", out var pinned));
        Assert.Equal(new ScreenPoint(100, 40), pinned!.PinState!.Position);
        var projected = WindowProjector.Project(pinned, Camera(1000, 2000, 8), Topology(Rect(0, 0, 1000, 1000)));
        Assert.Equal(100, projected.Bounds!.Left);
        Assert.Equal(PinMonitorState.Unavailable, projected.PinMonitorState);
        Assert.Equal("missing", pinned.PinState.MonitorId);
        Assert.True(WindowPinningGeometry.TryUnpin(pinned, Camera(1000, 2000, 8), out var unpinned));
        Assert.Equal(new VirtualPoint(1100, 2040), unpinned!.Bounds.Position);
        Assert.Equal(original.Bounds.Size, unpinned.Bounds.Size);
        Assert.Equal(original.Id, unpinned.Id);
        Assert.Equal(original.WorkspaceId, unpinned.WorkspaceId);
        Assert.Same(original.MatchRule, unpinned.MatchRule);
        Assert.Equal(original.State, unpinned.State);
        Assert.Same(profile, unpinned.LaunchProfile);
        Assert.False(unpinned.AutoLaunch);
        Assert.Null(original.PinState);
        Assert.Null(otherWindow.PinState);
    }

    [Fact]
    public void IdempotencyPreservesObjectsAndFailureReturnsNull()
    {
        var original = Window(0, 0);
        Assert.True(WindowPinningGeometry.TryUnpin(original, Camera(), out var same));
        Assert.Same(original, same);
        Assert.True(WindowPinningGeometry.TryPin(original, Camera(), null, out var pinned));
        Assert.True(WindowPinningGeometry.TryPin(pinned!, Camera(1e300), "other", out same));
        Assert.Same(pinned, same);
        Assert.False(WindowPinningGeometry.TryPin(Window(double.MaxValue, 0), Camera(-double.MaxValue), null, out var failed));
        Assert.Null(failed);
        var extreme = original.Pin(new(new(double.MaxValue, 0)));
        Assert.False(WindowPinningGeometry.TryUnpin(extreme, Camera(double.MaxValue), out failed));
        Assert.Null(failed);
    }

    [Fact]
    public void PinnedSizeMustBeRepresentableEvenWhenPositionIsFinite()
    {
        var invalid = Window(0, 0).Pin(new(new(1e300, 0)));
        Assert.False(WindowPinningGeometry.TryUnpin(invalid, Camera(), out var result));
        Assert.Null(result);
        Assert.Equal(WindowProjectionStatus.Unrepresentable, WindowProjector.Project(invalid, Camera(), Topology(Rect(0, 0))).Status);
    }

    [Fact]
    public void UnpinRejectsLossOfScreenPixelsAtHugeCameraPositions()
    {
        var pinned = Window(0, 0).Pin(new(new(1, 0)));
        Assert.False(WindowPinningGeometry.TryUnpin(pinned, Camera(1e16), out var result));
        Assert.Null(result);
        Assert.Equal(new ScreenPoint(1, 0), pinned.PinState!.Position);
    }

    [Fact]
    public void PinRejectsUnstableScreenRoundtripAndAllowsOrdinaryFloatingNoise()
    {
        Assert.False(WindowPinningGeometry.TryPin(Window(1e300, 0), Camera(1e300), null, out var failed));
        Assert.Null(failed);
        var ordinary = Window(.3, .7);
        Assert.True(WindowPinningGeometry.TryPin(ordinary, Camera(.1, .2), null, out var pinned));
        Assert.True(WindowPinningGeometry.TryUnpin(pinned!, Camera(.1, .2), out var unpinned));
        Assert.Equal(.3, unpinned!.Bounds.Position.X, 10);
    }
}
