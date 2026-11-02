using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class DesktopOverviewGeometryTests
{
    private static readonly PixelRect Desktop = new(-1920, -240, 2560, 1440);

    [Fact]
    public void Negative_desktop_origin_seeds_native_view_and_roundtrips_global_normal_camera()
    {
        var source = new CameraState(new(700, 1200), .25);
        Assert.True(DesktopOverviewGeometry.TryCreateView(Desktop, source, out var view));
        Assert.Equal(new CameraState(new(-1220, 960), 1), view);
        Assert.True(DesktopOverviewGeometry.TryNormalCamera(Desktop, view!, out var target));
        Assert.Equal(new CameraState(new(700, 1200), 1), target);
        Assert.Equal(.25, source.Zoom);
    }

    [Theory]
    [InlineData(-120, 1 / 1.2)]
    [InlineData(-60, 1 / 1.0954451150103321)]
    [InlineData(-240, 1 / 1.44)]
    public void Wheel_keeps_world_under_local_physical_cursor_including_fractional_detents(int delta, double zoom)
    {
        var initial = new CameraState(new(-1220, 960), 1);
        Assert.True(DesktopOverviewGeometry.TryWheel(initial, new(1200, 400), delta, out var view));
        Assert.Equal(zoom, view!.Zoom, 12);
        Assert.Equal(-20, view.Position.X + 1200 / view.Zoom, 9);
        Assert.Equal(1360, view.Position.Y + 400 / view.Zoom, 9);
    }

    [Theory]
    [InlineData(int.MinValue, .02)]
    [InlineData(int.MaxValue, 1)]
    public void Wheel_clamps_extreme_delta_without_overflow(int delta, double expected)
    {
        Assert.True(DesktopOverviewGeometry.TryWheel(new(new(0, 0), .5), new(100, 200), delta, out var view));
        Assert.Equal(expected, view!.Zoom);
        Assert.Equal(200, view.Position.X + 100 / view.Zoom, 9);
    }

    [Fact]
    public void Mmb_pan_uses_absolute_physical_distance_scaled_by_local_zoom()
    {
        Assert.True(DesktopOverviewGeometry.TryPan(new(new(100, 200), .25), new(500, 600), new(550, 575), out var view));
        Assert.Equal(new CameraState(new(-100, 300), .25), view);
    }

    [Fact]
    public void Pins_remain_at_screen_position_and_native_size_while_other_cards_follow_view()
    {
        var normal = Window();
        var pinned = normal.Pin(new(new(-1800, -120), "left"));
        var view = new CameraState(new(0, 100), .25);
        Assert.True(DesktopOverviewGeometry.TryProject(pinned, Desktop, view, out var pin));
        Assert.Equal(new ScreenRect(new(120, 120), new(400, 300)), pin);
        Assert.True(DesktopOverviewGeometry.TryProject(normal, Desktop, view, out var other));
        Assert.Equal(new ScreenRect(new(250, 100), new(100, 75)), other);
        Assert.Equal(new VirtualRect(new(1000, 500), new(400, 300)), pinned.Bounds);
    }

    [Fact]
    public void Return_at_one_hundred_percent_accepts_global_camera_once_and_never_edits_source()
    {
        var source = new CameraState(new(700, 1200), 1);
        var navigation = new DesktopOverviewNavigation(Desktop, source);
        Assert.True(navigation.TryWheel(new(1200, 400), -120, false, out var first));
        Assert.Null(first);
        Assert.True(navigation.TryPan(navigation.View, new(500, 600), new(550, 575)));
        Assert.True(navigation.TryWheel(new(1200, 400), 120, false, out var accepted));
        Assert.NotNull(accepted);
        Assert.Equal(640, accepted.Position.X, 9);
        Assert.Equal(1230, accepted.Position.Y, 9);
        Assert.Equal(1, accepted.Zoom);
        Assert.True(navigation.IsFinished);
        Assert.False(navigation.TryWheel(new(1200, 400), 120, false, out var again));
        Assert.Null(again);
        Assert.Equal(new CameraState(new(700, 1200), 1), source);
    }

    [Fact]
    public void Esc_or_lifetime_cancellation_never_accepts_and_prevents_late_wheel_or_pan()
    {
        var navigation = new DesktopOverviewNavigation(Desktop, new(new(700, 1200), 1));
        Assert.True(navigation.TryWheel(new(1200, 400), -120, false, out _));
        var before = navigation.View;
        navigation.Cancel();
        Assert.False(navigation.TryWheel(new(1200, 400), 240, false, out var accepted));
        Assert.Null(accepted);
        Assert.False(navigation.TryPan(before, new(0, 0), new(100, 100)));
        Assert.Equal(before, navigation.View);
    }

    [Fact]
    public void Active_pan_and_zero_delta_never_change_or_accept_camera()
    {
        var navigation = new DesktopOverviewNavigation(Desktop, new(new(700, 1200), 1));
        var initial = navigation.View;
        Assert.False(navigation.TryWheel(new(1200, 400), -120, true, out var accepted));
        Assert.Null(accepted);
        Assert.False(navigation.TryWheel(new(1200, 400), 0, false, out accepted));
        Assert.Null(accepted);
        Assert.Equal(initial, navigation.View);
    }

    [Fact]
    public void Overflow_geometry_and_non_native_return_are_refused_without_partial_results()
    {
        Assert.False(DesktopOverviewGeometry.TryCreateView(default, new(new(0, 0), 1), out var result));
        Assert.Null(result);
        Assert.False(DesktopOverviewGeometry.TryWheel(new(new(double.MaxValue, 0), .5), new(double.MaxValue, 0), -120, out result));
        Assert.Null(result);
        Assert.False(DesktopOverviewGeometry.TryPan(new(new(double.MaxValue, 0), 1), new(double.MaxValue, 0), new(-double.MaxValue, 0), out result));
        Assert.Null(result);
        Assert.False(DesktopOverviewGeometry.TryNormalCamera(Desktop, new(new(0, 0), .5), out result));
        Assert.Null(result);
    }

    private static WindowPlacement Window() => new(Guid.NewGuid(), Guid.NewGuid(), new("probe"), new(new(1000, 500), new(400, 300)));
}
