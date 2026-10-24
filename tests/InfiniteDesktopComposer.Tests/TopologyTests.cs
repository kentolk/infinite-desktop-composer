using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;
using static InfiniteDesktopComposer.Tests.ProjectionTests;
namespace InfiniteDesktopComposer.Tests;
public class TopologyTests
{

    [Fact]
    public void RegionsKeepGapsAndIgnoreZoom()
    {
        var topology = Topology(Rect(-200, 0), Rect(100, 0));
        Assert.True(topology.TryGetVisibleWorldRegions(Camera(20, 30, .1), out var regions));
        Assert.Equal(new[] { -180d, 120d }, regions!.Select(r => r.Position.X));
        Assert.All(regions!, r => Assert.Equal(100, r.Size.Width));
    }

    [Fact]
    public void WorkAreaAndOverlapUseActualRectangles()
    {
        var topology = new DesktopTopology(new[] { new ProjectionMonitor("a", Rect(0, 0), Rect(0, 20, 100, 80)), new ProjectionMonitor("b", Rect(50, 0), Rect(50, 0)) });
        Assert.Equal(2, topology.Intersecting(Rect(60, 0, 10, 10)).Count);
        Assert.Single(topology.Intersecting(Rect(60, 0, 10, 10), true));
        Assert.Empty(topology.Intersecting(Rect(150, 0)));
    }

    [Fact]
    public void TopologyCopiesInputAndChecksIdentity()
    {
        var monitor = new ProjectionMonitor("runtime", Rect(0, 0), Rect(0, 0), persistentId: "stable");
        var input = new List<ProjectionMonitor> { monitor };
        var topology = new DesktopTopology(input);
        input.Clear();
        Assert.Single(topology.Monitors);
        Assert.Equal(PinMonitorState.Available, topology.GetPinMonitorState(new(new(0, 0), "stable")));
        Assert.Equal(PinMonitorState.Unavailable, topology.GetPinMonitorState(new(new(0, 0), "runtime")));
        Assert.Equal(PinMonitorState.Unspecified, topology.GetPinMonitorState(new(new(0, 0))));
        Assert.Throws<ArgumentException>(() => new DesktopTopology(new[] { monitor, monitor }));
        Assert.Throws<ArgumentException>(() => new ProjectionMonitor("bad", Rect(0, 0), Rect(-1, 0)));
        Assert.Throws<ArgumentException>(() => new DesktopTopology(new[] { monitor, new ProjectionMonitor("other", Rect(0, 0), Rect(0, 0), persistentId: "stable") }));
    }

    [Fact]
    public void EmptyAndFailedRegionsAreAtomic()
    {
        Assert.True(Topology().TryGetVisibleWorldRegions(Camera(), out var empty));
        Assert.Empty(empty!);
        Assert.False(Topology(Rect(0, 0), Rect(1e300, 0, 1e290, 100)).TryGetVisibleWorldRegions(Camera(double.MaxValue), out var regions));
        Assert.Null(regions);
    }

    [Fact]
    public void RemovalAndRuntimeReplacementNeverMasqueradeAsPersistentIdentity()
    {
        var pin = new PinState(new(-50, 10), "physical");
        Assert.Equal(PinMonitorState.Unavailable, Topology().GetPinMonitorState(pin));
        var topology = new DesktopTopology(new[] { new ProjectionMonitor("physical", Rect(0, 0), Rect(0, 0), persistentId: "replacement") });
        Assert.Equal(PinMonitorState.Unavailable, topology.GetPinMonitorState(pin));
        Assert.Equal("physical", pin.MonitorId);
        Assert.Throws<NotSupportedException>(() => ((IList<ProjectionMonitor>)topology.Monitors).Clear());
    }

    [Fact]
    public void NullsAndBlankIdentitiesAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new DesktopTopology(null!));
        Assert.Throws<ArgumentNullException>(() => new DesktopTopology(new ProjectionMonitor[] { null! }));
        Assert.Throws<ArgumentException>(() => new ProjectionMonitor(" ", Rect(0, 0), Rect(0, 0)));
        Assert.Throws<ArgumentException>(() => new ProjectionMonitor("a", Rect(0, 0), Rect(0, 0), persistentId: " "));
        Assert.Throws<ArgumentNullException>(() => Topology().Intersecting(null!));
        Assert.Throws<ArgumentNullException>(() => Topology().GetPinMonitorState(null!));
        Assert.Throws<ArgumentNullException>(() => Topology().TryGetVisibleWorldRegions(null!, out _));
    }
}
