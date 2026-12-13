using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class OverviewEditorGeometryTests
{
    [Theory]
    [InlineData(SavedWindowState.Normal, false, true, false, true)]
    [InlineData(SavedWindowState.Normal, true, true, false, false)]
    [InlineData(SavedWindowState.Minimized, false, true, false, false)]
    [InlineData(SavedWindowState.Maximized, false, true, false, false)]
    [InlineData(SavedWindowState.Normal, false, false, false, false)]
    [InlineData(SavedWindowState.Normal, false, true, true, false)]
    public void Edit_gate_preserves_read_only_and_source_availability(SavedWindowState state, bool pinned, bool available, bool applying, bool expected)
    {
        var window = new WindowPlacement(Guid.NewGuid(), Guid.NewGuid(), new("test"), new(new(0, 0), new(64, 48)), state,
            pinned ? new PinState(new(0, 0)) : null);
        Assert.Equal(expected, OverviewEditorGeometry.AllowsEditing(window, available, applying));
    }

    [Fact]
    public void Camera_only_draft_is_clean_but_bounds_edit_is_dirty_without_mutating_source()
    {
        var id = Guid.NewGuid(); var workspace = new WorkspaceIdentity(Guid.NewGuid(), "test");
        var source = new WorkspaceSession(workspace, new CameraState(new(100, 200), 1), [new(id, workspace.Id, new("test"), new(new(0, 0), new(100, 100)))]);
        var draft = new OverviewDraft(source).WithCamera(new CameraState(new(-1000, 500), .2));
        Assert.False(OverviewEditorGeometry.HasChanges(draft));
        Assert.True(OverviewEditorGeometry.HasChanges(draft.WithWindowBounds(id, new(new(20, 30), new(100, 100)))));
        Assert.Equal(new VirtualPoint(0, 0), source.Windows[0].Bounds.Position);
    }

    [Theory]
    [InlineData(-20, 30, 64, 48, true)]
    [InlineData(0, 0, 63, 48, false)]
    [InlineData(0, 0, 64, 47, false)]
    [InlineData(double.NaN, 0, 64, 48, false)]
    [InlineData(0, 0, double.PositiveInfinity, 48, false)]
    [InlineData(double.MaxValue, 0, double.MaxValue, 48, false)]
    public void Numeric_bounds_require_finite_edges_and_existing_minima(double x, double y, double w, double h, bool valid)
        => Assert.Equal(valid, OverviewEditorGeometry.TryBounds(x, y, w, h, out _));

    [Fact]
    public void Empty_layout_fits_actual_negative_monitor_in_normal_camera_plane()
    {
        var source = new CameraState(new(500, 300), .2);
        var topology = new DesktopTopology([new ProjectionMonitor("left", new(new(-1200, -200), new(1000, 800)), new(new(-1200, -200), new(1000, 760)))]);
        var scene = OverviewEditorGeometry.Scene([], source, topology);
        Assert.Equal(new VirtualRect(new(-700, 100), new(1000, 800)), Assert.Single(scene));
        Assert.True(OverviewEditorGeometry.TryFit(scene, new(600, 400), source, out var fit));
        Assert.True(fit!.Zoom <= 1);
        Assert.Equal(new CameraState(new(500, 300), .2), source);
    }

    [Fact]
    public void Mini_map_navigation_preserves_zoom_and_source_camera()
    {
        var original = new CameraState(new(2, 3), .5);
        var result = OverviewEditorGeometry.CenterView(new(100, 200), new(800, 600), original);
        Assert.Equal(new CameraState(new(-700, -400), .5), result);
        Assert.Equal(new CameraState(new(2, 3), .5), original);
    }
}
