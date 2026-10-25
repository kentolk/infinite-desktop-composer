using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class CameraNavigationTests
{
    [Fact]
    public void Far_world_window_is_centered_at_native_size_without_changing_saved_zoom_or_geometry()
    {
        var placement = Window(1e9, -1e9);
        var originalBounds = placement.Bounds;
        var camera = new CameraState(new(20, 30), .625);
        var monitor = Monitor(0, 0, 1920, 1080, 0, 40, 1920, 1000);

        Assert.True(CameraNavigation.TryCenter(placement, monitor, camera, out var target));

        Assert.Equal(new VirtualPoint(999999440, -1000000240), target!.Position);
        Assert.Equal(.625, target.Zoom);
        AssertNative(placement, monitor, target, new(560, 240, 1360, 840));
        Assert.Same(originalBounds, placement.Bounds);
        Assert.Equal(new VirtualPoint(1e9, -1e9), placement.Bounds.Position);
        Assert.Equal(new VirtualPoint(20, 30), camera.Position);
    }

    [Fact]
    public void Negative_monitor_origin_and_inset_work_area_are_used_in_physical_pixels()
    {
        var placement = Window(2000, 3000);
        var monitor = Monitor(-1920, -1080, 1920, 1080, -1880, -1040, 1840, 1000);

        Assert.True(CameraNavigation.TryCenter(placement, monitor, new(new(0, 0), .25), out var target));

        Assert.Equal(new VirtualPoint(3360, 3840), target!.Position);
        AssertNative(placement, monitor, target, new(-1360, -840, -560, -240));
        Assert.Equal(.25, target.Zoom);
    }

    [Fact]
    public void Asymmetric_work_area_offset_determines_the_target_center()
    {
        var placement = Window(50, 75);
        var monitor = Monitor(0, 0, 2400, 1400, 300, 200, 2000, 1100);

        Assert.True(CameraNavigation.TryCenter(placement, monitor, new(new(8000, 9000), 2), out var target));

        Assert.Equal(new VirtualPoint(-850, -375), target!.Position);
        AssertNative(placement, monitor, target, new(900, 450, 1700, 1050));
        Assert.Equal(2, target.Zoom);
    }

    [Fact]
    public void Half_pixel_center_uses_the_existing_native_edge_rounding()
    {
        var placement = Window(1000, 2000);
        var monitor = Monitor(-100, -50, 1921, 1081, -100, -50, 1921, 1081);

        Assert.True(CameraNavigation.TryCenter(placement, monitor, new(new(0, 0), 1), out var target));

        Assert.Equal(new VirtualPoint(539.5, 1809.5), target!.Position);
        AssertNative(placement, monitor, target, new(461, 191, 1261, 791));
    }

    [Theory]
    [InlineData(SavedWindowState.Normal, true)]
    [InlineData(SavedWindowState.Minimized, false)]
    [InlineData(SavedWindowState.Maximized, false)]
    public void Pinned_or_non_normal_window_has_no_navigation_target(SavedWindowState state, bool pinned)
    {
        var placement = Window(1000, 2000).WithState(state);
        if (pinned) placement = placement.Pin(new(new(30, 40)));
        var camera = new CameraState(new(90, 100), .75);
        var originalBounds = placement.Bounds;

        Assert.False(CameraNavigation.TryCenter(placement, StandardMonitor(), camera, out var target));

        Assert.Null(target);
        Assert.Equal(new VirtualPoint(90, 100), camera.Position);
        Assert.Same(originalBounds, placement.Bounds);
        Assert.Equal(state, placement.State);
    }

    [Theory]
    [InlineData(1e30, 0, 800, 600)]
    [InlineData(0, -1e30, 800, 600)]
    [InlineData(1e16, 0, 800.5, 600)]
    [InlineData(double.MaxValue, 0, double.MaxValue, 600)]
    public void Lost_world_size_precision_or_overflow_is_refused(double x, double y, double width, double height)
    {
        Assert.False(CameraNavigation.TryCenter(Window(x, y, width, height), StandardMonitor(), new(new(0, 0), 1), out var target));
        Assert.Null(target);
    }

    [Fact]
    public void Target_translation_that_loses_a_physical_half_pixel_edge_is_refused()
    {
        var monitor = Monitor(0, 0, 1921, 1000, 0, 0, 1921, 1000);
        Assert.False(CameraNavigation.TryCenter(Window(1e16, 0), monitor, new(new(0, 0), 1), out var target));
        Assert.Null(target);
    }

    [Theory]
    [InlineData(30000)]
    [InlineData(-32000)]
    public void Target_native_edges_outside_the_safe_envelope_are_refused(double monitorLeft)
    {
        var monitor = Monitor(monitorLeft, 0, 1920, 1080, monitorLeft, 0, 1920, 1080);
        Assert.False(CameraNavigation.TryCenter(Window(1e9, 0), monitor, new(new(0, 0), 1), out var target));
        Assert.Null(target);
    }

    [Fact]
    public void Native_envelope_boundary_is_inclusive()
    {
        var placement = Window(1e9, 0, 1000, 600);
        var monitor = Monitor(29000, 0, 1000, 1000, 29000, 0, 1000, 1000);
        Assert.True(CameraNavigation.TryCenter(placement, monitor, new(new(0, 0), 1), out var target));
        AssertNative(placement, monitor, target!, new(29000, 200, 30000, 800));
    }

    private static void AssertNative(WindowPlacement placement, ProjectionMonitor monitor, CameraState camera, PixelRect expected)
    {
        var projection = WindowProjector.Project(placement, camera, new([monitor]));
        Assert.Equal(WindowProjectionStatus.Visible, projection.Status);
        Assert.Equal(expected, projection.NativeBounds);
        var native = projection.NativeBounds!.Value;
        Assert.Equal(placement.Bounds.Size.Width, native.Width);
        Assert.Equal(placement.Bounds.Size.Height, native.Height);
        Assert.InRange(Math.Abs((native.Left + native.Right) / 2.0 - (monitor.WorkArea.Left + monitor.WorkArea.Size.Width / 2)), 0, .5);
        Assert.InRange(Math.Abs((native.Top + native.Bottom) / 2.0 - (monitor.WorkArea.Top + monitor.WorkArea.Size.Height / 2)), 0, .5);
    }

    private static WindowPlacement Window(double x, double y, double width = 800, double height = 600) =>
        new(Guid.NewGuid(), Guid.NewGuid(), new("test"), new(new(x, y), new(width, height)));

    private static ProjectionMonitor StandardMonitor() => Monitor(0, 0, 1920, 1080, 0, 0, 1920, 1080);

    private static ProjectionMonitor Monitor(double x, double y, double width, double height,
        double workX, double workY, double workWidth, double workHeight) =>
        new("navigation-monitor", new(new(x, y), new(width, height)), new(new(workX, workY), new(workWidth, workHeight)));
}
