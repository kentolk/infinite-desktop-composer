using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public class ProjectionTests
{
    internal static ScreenRect Rect(double x, double y, double w = 100, double h = 100) => new(new(x, y), new(w, h));
    internal static WindowPlacement Window(double x, double y, double w = 20, double h = 20) => new(Guid.NewGuid(), Guid.NewGuid(), new("test"), new(new(x, y), new(w, h)));
    internal static CameraState Camera(double x = 0, double y = 0, double zoom = 1) => new(new(x, y), zoom);
    internal static DesktopTopology Topology(params ScreenRect[] bounds) => new(bounds.Select((r, i) => new ProjectionMonitor($"runtime{i}", r, r)));


    [Fact]
    public void NormalProjectionIgnoresZoomAndTranslatesByCameraDrag()
    {
        var window = Window(300, 40);
        var result = WindowProjector.Project(window, Camera(200, 0, .25), Topology(Rect(0, 0, 1000, 1000)));
        Assert.Equal(WindowProjectionStatus.Visible, result.Status);
        Assert.Equal(100, result.Bounds!.Left);
        Assert.Equal(20, result.NativeBounds!.Value.Width);
        Assert.Equal(300, window.Bounds.Position.X);
    }

    [Fact]
    public void GapAndTouchingAreOffscreenAndFarCoordinatesNeverBecomeNative()
    {
        var topology = Topology(Rect(-200, 0), Rect(100, 0));
        foreach (var window in new[] { Window(0, 0), Window(200, 0), Window(1e12, 0) })
        {
            var result = WindowProjector.Project(window, Camera(), topology);
            Assert.Equal(WindowProjectionStatus.Offscreen, result.Status);
            Assert.Null(result.NativeBounds);
        }
    }

    [Fact]
    public void HugeWorldCameraCancellationOccursBeforeAddingSize()
    {
        var result = WindowProjector.Project(Window(1e300, 1e300), Camera(1e300, 1e300), Topology(Rect(0, 0)));
        Assert.Equal(WindowProjectionStatus.Visible, result.Status);
        Assert.Equal(0, result.NativeBounds!.Value.Left);
    }
    [Theory]
    [InlineData(.1, .1)]
    [InlineData(2147483646.8, 2)]
    [InlineData(-2147483648d, 4294967295d)]
    public void UnsafeRoundedGeometryHasNoNativeOutput(double x, double width)
    {
        var result = WindowProjector.Project(Window(x, 0, width), Camera(), Topology(Rect(-3e9, -100, 6e9, 1000)));
        Assert.Equal(WindowProjectionStatus.Unrepresentable, result.Status);
        Assert.Null(result.NativeBounds);
        Assert.NotNull(result.Bounds);
    }

    [Fact]
    public void EmptyTopologyAndOverflowAreExplicit()
    {
        Assert.Equal(WindowProjectionStatus.NoMonitors, WindowProjector.Project(Window(0, 0), Camera(), Topology()).Status);
        var result = WindowProjector.Project(Window(double.MaxValue, 0), Camera(-double.MaxValue), Topology(Rect(0, 0)));
        Assert.Equal(WindowProjectionStatus.Unrepresentable, result.Status);
        Assert.Null(result.Bounds);
        Assert.Null(result.NativeBounds);
    }

    [Fact]
    public void RoundedEdgesUseAwayFromZero()
    {
        var result = WindowProjector.Project(Window(-.5, .5, 20, 20), Camera(), Topology(Rect(-100, -100, 200, 200)));
        Assert.Equal(-1, result.NativeBounds!.Value.Left);
        Assert.Equal(1, result.NativeBounds!.Value.Top);
        Assert.Equal(20, result.NativeBounds!.Value.Right);
    }

    [Fact]
    public void Int32BoundaryRemainsUsableWhenEdgesAndWidthAreSafe()
    {
        var result = WindowProjector.Project(Window(int.MaxValue - 20, 0), Camera(), Topology(Rect(int.MaxValue - 100d, 0)));
        Assert.Equal(WindowProjectionStatus.Visible, result.Status);
        Assert.Equal(int.MaxValue, result.NativeBounds!.Value.Right);
        Assert.Equal(20, result.NativeBounds.Value.Width);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)result.VisibleMonitorIds).Add("injected"));
    }

    [Fact]
    public void RequiredInputsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => WindowProjector.Project(null!, Camera(), Topology()));
        Assert.Throws<ArgumentNullException>(() => WindowProjector.Project(Window(0, 0), null!, Topology()));
        Assert.Throws<ArgumentNullException>(() => WindowProjector.Project(Window(0, 0), Camera(), null!));
    }
}
