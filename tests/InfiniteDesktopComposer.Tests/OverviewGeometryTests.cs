using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class OverviewGeometryTests
{
    [Fact]
    public void Drag_uses_absolute_deltas_and_never_mutates_its_initial_rectangle()
    {
        var initial = Rect(1000, 500, 400, 300);
        Assert.True(OverviewGeometry.TryEdit(initial, 10, 20, OverviewResizeEdges.None, false, out var first));
        Assert.True(OverviewGeometry.TryEdit(initial, 500, 300, OverviewResizeEdges.None, false, out var final));
        Assert.Equal(Rect(1010, 520, 400, 300), first);
        Assert.Equal(Rect(1500, 800, 400, 300), final);
        Assert.Equal(Rect(1000, 500, 400, 300), initial);
    }

    [Fact]
    public void Drag_keeps_fractional_size_exactly_instead_of_recalculating_from_edges()
    {
        var initial = Rect(1000.1, 500.2, 400.3, 300.4);
        Assert.True(OverviewGeometry.TryEdit(initial, 1.2, -2.3, OverviewResizeEdges.None, false, out var result));
        Assert.Equal(initial.Size, result!.Size);
    }

    [Theory]
    [InlineData(OverviewResizeEdges.Left, 130, 200, 370, 300)]
    [InlineData(OverviewResizeEdges.Top, 100, 240, 400, 260)]
    [InlineData(OverviewResizeEdges.Right, 100, 200, 430, 300)]
    [InlineData(OverviewResizeEdges.Bottom, 100, 200, 400, 340)]
    [InlineData(OverviewResizeEdges.Left | OverviewResizeEdges.Top, 130, 240, 370, 260)]
    [InlineData(OverviewResizeEdges.Right | OverviewResizeEdges.Top, 100, 240, 430, 260)]
    [InlineData(OverviewResizeEdges.Left | OverviewResizeEdges.Bottom, 130, 200, 370, 340)]
    [InlineData(OverviewResizeEdges.Right | OverviewResizeEdges.Bottom, 100, 200, 430, 340)]
    public void Eight_handles_resize_only_the_named_edges(OverviewResizeEdges edges, double x, double y, double width, double height)
    {
        Assert.True(OverviewGeometry.TryEdit(Rect(100, 200, 400, 300), 30, 40, edges, false, out var result));
        Assert.Equal(Rect(x, y, width, height), result);
    }

    [Theory]
    [InlineData(-113, 29, -120, 20)]
    [InlineData(-110, 30, -120, 40)]
    [InlineData(110, -30, 120, -40)]
    public void Drag_snaps_absolute_world_positions_to_twenty_including_negative_ties(double x, double y, double expectedX, double expectedY)
    {
        Assert.True(OverviewGeometry.TryEdit(Rect(x, y, 401, 303), 0, 0, OverviewResizeEdges.None, true, out var result));
        Assert.Equal(Rect(expectedX, expectedY, 401, 303), result);
    }

    [Theory]
    [InlineData(OverviewResizeEdges.Left, 140, 360)]
    [InlineData(OverviewResizeEdges.Right, 100, 440)]
    public void Resize_snaps_active_edge_and_preserves_opposite_edge(OverviewResizeEdges edge, double x, double width)
    {
        Assert.True(OverviewGeometry.TryEdit(Rect(100, 200, 400, 300), 31, 999, edge, true, out var result));
        Assert.Equal(Rect(x, 200, width, 300), result);
    }

    [Theory]
    [InlineData(OverviewResizeEdges.Left | OverviewResizeEdges.Top, 1000, 1000, 436, 452)]
    [InlineData(OverviewResizeEdges.Right | OverviewResizeEdges.Bottom, -1000, -1000, 100, 200)]
    public void Resize_cannot_cross_opposite_edges_and_clamps_to_sixtyfour_by_fortyeight(
        OverviewResizeEdges edges, double dx, double dy, double x, double y)
    {
        Assert.True(OverviewGeometry.TryEdit(Rect(100, 200, 400, 300), dx, dy, edges, true, out var result));
        Assert.Equal(Rect(x, y, 64, 48), result);
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(0, double.NegativeInfinity)]
    [InlineData(double.MaxValue, double.MaxValue)]
    public void Invalid_or_collapsed_drag_is_refused_without_partial_result(double dx, double dy)
    {
        Assert.False(OverviewGeometry.TryEdit(Rect(100, 200, 400, 300), dx, dy, OverviewResizeEdges.None, false, out var result));
        Assert.Null(result);
    }

    [Theory]
    [InlineData((OverviewResizeEdges)16)]
    [InlineData(OverviewResizeEdges.Left | OverviewResizeEdges.Right)]
    [InlineData(OverviewResizeEdges.Top | OverviewResizeEdges.Bottom)]
    public void Invalid_or_opposing_resize_edges_are_refused(OverviewResizeEdges edges)
    {
        Assert.False(OverviewGeometry.TryEdit(Rect(100, 200, 400, 300), 10, 20, edges, false, out var result));
        Assert.Null(result);
    }

    [Fact]
    public void Invalid_initial_edges_and_below_minimum_drag_do_not_cause_implicit_resize()
    {
        Assert.False(OverviewGeometry.TryEdit(Rect(1e20, 0, 100, 300), 0, 0, OverviewResizeEdges.None, false, out _));
        Assert.False(OverviewGeometry.TryEdit(Rect(100, 200, 32, 16), 10, 20, OverviewResizeEdges.None, false, out _));
    }

    [Fact]
    public void Free_display_bounds_reuse_world_geometry_without_considering_saved_zoom()
    {
        var placement = Window(1000, 500, 400, 300);
        Assert.True(OverviewGeometry.TryDisplayBounds(placement, new(new(500, 600), .25), out var bounds));
        Assert.Same(placement.Bounds, bounds);
    }

    [Fact]
    public void Pinned_card_uses_screen_position_in_source_camera_plane_at_native_scale()
    {
        var placement = Window(-9000, -8000, 400, 300).Pin(new(new(30, -40), "monitor"));
        Assert.True(OverviewGeometry.TryDisplayBounds(placement, new(new(1000, 2000), .25), out var bounds));
        Assert.Equal(Rect(1030, 1960, 400, 300), bounds);
        Assert.Equal(new ScreenPoint(30, -40), placement.PinState!.Position);
        Assert.Equal(Rect(-9000, -8000, 400, 300), placement.Bounds);
    }

    [Fact]
    public void Pin_inverse_that_loses_screen_coordinates_is_refused()
    {
        var placement = Window(0, 0, 400, 300).Pin(new(new(1, 2)));
        Assert.False(OverviewGeometry.TryDisplayBounds(placement, new(new(1e20, 1e20), 1), out var result));
        Assert.Null(result);
    }

    [Fact]
    public void Display_refuses_collapsed_world_edges()
    {
        Assert.False(OverviewGeometry.TryDisplayBounds(Window(1e20, 0, 100, 300), new(new(0, 0), 1), out var result));
        Assert.Null(result);
    }

    [Fact]
    public void Fit_is_centered_with_thirtytwo_physical_pixel_padding()
    {
        var placement = Window(1000, 500, 1600, 800);
        Assert.True(OverviewGeometry.TryFit([placement], new(new(-100, -200), .75), new(864, 464), out var view));
        Assert.Equal(new VirtualPoint(936, 436), view!.Position);
        Assert.Equal(.5, view.Zoom);
        Assert.True(CoordinateTransform.TryWorldRectToScreen(placement.Bounds, view, new(0, 0), out var projected));
        Assert.Equal(new ScreenPoint(32, 32), projected!.Position);
        Assert.Equal(new ScreenSize(800, 400), projected.Size);
    }

    [Fact]
    public void Fit_unions_negative_and_positive_cards_and_caps_zoom_at_one()
    {
        var windows = new[] { Window(-500, -300, 200, 100), Window(400, 600, 100, 200) };
        Assert.True(OverviewGeometry.TryFit(windows, new(new(700, 900), 3), new(1100, 1200), out var view));
        Assert.Equal(new VirtualPoint(-550, -350), view!.Position);
        Assert.Equal(1, view.Zoom);
    }

    [Fact]
    public void Fit_uses_pinned_display_rectangle_instead_of_stale_world_position()
    {
        var window = Window(-1e9, -1e9, 1600, 800).Pin(new(new(0, 0)));
        Assert.True(OverviewGeometry.TryFit([window], new(new(1000, 500), .1), new(864, 464), out var view));
        Assert.Equal(new VirtualPoint(936, 436), view!.Position);
        Assert.Equal(.5, view.Zoom);
    }

    [Fact]
    public void Tiny_viewport_reduces_padding_proportionally_and_still_fits()
    {
        var window = Window(0, 0, 100, 100);
        Assert.True(OverviewGeometry.TryFit([window], new(new(0, 0), 1), new(10, 8), out var view));
        Assert.Equal(.04, view!.Zoom);
        Assert.True(CoordinateTransform.TryWorldRectToScreen(window.Bounds, view, new(0, 0), out var projected));
        Assert.Equal(new ScreenPoint(3, 2), projected!.Position);
        Assert.Equal(new ScreenSize(4, 4), projected.Size);
    }

    [Fact]
    public void Empty_fit_keeps_source_position_at_zoom_one()
    {
        Assert.True(OverviewGeometry.TryFit([], new(new(1000, -2000), .25), new(800, 600), out var view));
        Assert.Equal(new VirtualPoint(1000, -2000), view!.Position);
        Assert.Equal(1, view.Zoom);
    }

    [Fact]
    public void Fit_refuses_overflow_union_and_unrepresentable_cards_without_partial_view()
    {
        var camera = new CameraState(new(0, 0), 1);
        Assert.False(OverviewGeometry.TryFit([Window(-1e308, 0, 1e307, 100), Window(1e308, 0, 1e307, 100)], camera, new(800, 600), out var overflow));
        Assert.Null(overflow);
        Assert.False(OverviewGeometry.TryFit([Window(1e20, 0, 100, 300)], camera, new(800, 600), out var collapsed));
        Assert.Null(collapsed);
    }

    private static VirtualRect Rect(double x, double y, double width, double height) => new(new(x, y), new(width, height));
    private static WindowPlacement Window(double x, double y, double width, double height) =>
        new(Guid.NewGuid(), Guid.Parse("ccfc6f14-68a4-46bd-9074-c3928af5869c"), new("probe"), Rect(x, y, width, height));
}
