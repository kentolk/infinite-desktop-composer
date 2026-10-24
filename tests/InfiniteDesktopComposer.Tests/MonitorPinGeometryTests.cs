using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public class MonitorPinGeometryTests
{
    [Fact]
    public void NegativeMonitorOriginIsStoredAsRelativeOffset()
    {
        var topology = new DesktopTopology([Monitor("left", -1920, 0, 0, 1080, "device-left")]);
        Assert.True(MonitorPinGeometry.TryCapture(new(-1800, 120, -1200, 520), topology, out var anchor));
        Assert.Equal("device-left", anchor!.MonitorId);
        Assert.Equal(new PixelRect(120, 120, 720, 520), anchor.RelativeBounds);
        Assert.True(MonitorPinGeometry.TryResolve(anchor, topology, out var resolved));
        Assert.Equal(new PixelRect(-1800, 120, -1200, 520), resolved);
    }

    [Fact]
    public void StableDeviceSurvivesRuntimeIdOriginAndOrderChanges()
    {
        var oldTopology = new DesktopTopology([Monitor("old-left", -1920, 0, 0, 1080, "same-device"), Monitor("primary", 0, 0, 1920, 1080, "main", true)]);
        Assert.True(MonitorPinGeometry.TryCapture(new(-1800, 120, -1200, 520), oldTopology, out var anchor));
        var changed = new DesktopTopology([Monitor("primary", 0, 0, 1920, 1080, "main", true), Monitor("new-right", 1920, -300, 3840, 780, "same-device")]);
        Assert.True(MonitorPinGeometry.TryResolve(anchor!, changed, out var resolved));
        Assert.Equal(new PixelRect(2040, -180, 2640, 220), resolved);
    }

    [Fact]
    public void LargestOverlapDeterminesDeviceAndPrimaryBreaksTies()
    {
        var primary = Monitor("primary", 0, 0, 1000, 800, "main", true);
        var other = Monitor("other", 1000, 0, 2000, 800, "other");
        var topology = new DesktopTopology([other, primary]);
        Assert.True(MonitorPinGeometry.TryCapture(new(900, 100, 1300, 400), topology, out var right));
        Assert.Equal("other", right!.MonitorId);
        Assert.True(MonitorPinGeometry.TryCapture(new(800, 100, 1200, 400), topology, out var tie));
        Assert.Equal("main", tie!.MonitorId);
    }

    [Fact]
    public void UnknownDeviceIsNeverReplacedByNearbyKnownDevice()
    {
        var topology = new DesktopTopology([Monitor("unknown", 0, 0, 1000, 800, null), Monitor("known", 1000, 0, 2000, 800, "known")]);
        Assert.False(MonitorPinGeometry.TryCapture(new(800, 100, 1100, 400), topology, out var anchor));
        Assert.Null(anchor);
        Assert.False(MonitorPinGeometry.TryResolve(new("missing", new(100, 100, 500, 400)), topology, out _));
    }

    [Fact]
    public void DisconnectedEmptyAndOffscreenCaptureCannotGuessIdentity()
    {
        var monitor = new DesktopTopology([Monitor("main", 0, 0, 1000, 800, "main", true)]);
        Assert.False(MonitorPinGeometry.TryCapture(new(2000, 2000, 2300, 2200), monitor, out _));
        Assert.False(MonitorPinGeometry.TryCapture(new(100, 100, 400, 300), new([]), out _));
        Assert.False(MonitorPinGeometry.TryMakeVisible(new(100, 100, 400, 300), new([]), out _));
    }

    [Fact]
    public void ReconnectionPreservesPartlyOffscreenPositionWithReachableTitle()
    {
        var topology = new DesktopTopology([Monitor("main", 0, 0, 1000, 800, "main", true)]);
        Assert.True(MonitorPinGeometry.TryResolve(new("main", new(-200, 100, 300, 400)), topology, out var bounds));
        Assert.Equal(new PixelRect(-200, 100, 300, 400), bounds);
    }

    [Fact]
    public void ChangedResolutionMakesOriginalTitleAreaReachableWithoutResizing()
    {
        var topology = new DesktopTopology([Monitor("main", 0, 0, 800, 600, "main", true)]);
        Assert.True(MonitorPinGeometry.TryResolve(new("main", new(1500, 900, 2000, 1200)), topology, out var bounds));
        Assert.Equal(new PixelRect(736, 528, 1236, 828), bounds);
    }

    [Fact]
    public void FloatingFallbackFitsInPrimaryWorkAreaAndPreservesSize()
    {
        var topology = new DesktopTopology([Monitor("other", -1000, 0, 0, 800, "other"), Monitor("main", 0, 0, 1000, 800, "main", true)]);
        Assert.True(MonitorPinGeometry.TryMakeVisible(new(2100, 100, 2500, 400), topology, out var visible));
        Assert.Equal(new PixelRect(600, 100, 1000, 400), visible);
    }

    [Fact]
    public void AlreadyAccessibleFloatingWindowDoesNotJumpToPrimary()
    {
        var topology = new DesktopTopology([Monitor("other", -1000, 0, 0, 800, "other"), Monitor("main", 0, 0, 1000, 800, "main", true)]);
        var original = new PixelRect(-800, 100, -400, 400);
        Assert.True(MonitorPinGeometry.TryMakeVisible(original, topology, out var visible));
        Assert.Equal(original, visible);
    }

    [Fact]
    public void OversizeWindowKeepsItsTitleAccessibleAndSizeUnchanged()
    {
        var topology = new DesktopTopology([Monitor("main", 0, 0, 800, 600, "main", true)]);
        Assert.True(MonitorPinGeometry.TryMakeVisible(new(2000, 2000, 3200, 2900), topology, out var visible));
        Assert.Equal(new PixelRect(0, 0, 1200, 900), visible);
    }

    [Theory]
    [InlineData(30001, 100, 30101, 200)]
    [InlineData(-30101, 100, -30001, 200)]
    [InlineData(100, 100, 100, 200)]
    public void InvalidOrOutOfEnvelopeAnchorsAreRejected(int left, int top, int right, int bottom)
    {
        var topology = new DesktopTopology([Monitor("main", 0, 0, 1000, 800, "main", true)]);
        Assert.False(MonitorPinGeometry.TryResolve(new("main", new(left, top, right, bottom)), topology, out _));
        Assert.False(MonitorPinGeometry.TryCapture(new(left, top, right, bottom), topology, out _));
    }

    [Fact]
    public void OverflowAndHugeSizeCannotProduceNativeBounds()
    {
        var topology = new DesktopTopology([Monitor("main", 1000, 0, 2000, 800, "main", true)]);
        Assert.False(MonitorPinGeometry.TryResolve(new("main", new(int.MaxValue - 100, 100, int.MaxValue, 200)), topology, out _));
        Assert.False(MonitorPinGeometry.TryMakeVisible(new(int.MinValue, 0, int.MaxValue, 100), topology, out _));
    }

    private static ProjectionMonitor Monitor(string runtime, int left, int top, int right, int bottom, string? id, bool primary = false) =>
        new(runtime, new(new(left, top), new(right - left, bottom - top)),
            new(new(left, top), new(right - left, bottom - top - 40)), primary, persistentId: id);
}
