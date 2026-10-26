using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Diagnostics;

internal static class OverviewEditorGeometry
{
    internal static bool AllowsEditing(WindowPlacement? window, bool sourceAvailable, bool applying)
        => !applying && sourceAvailable && window is { State: SavedWindowState.Normal, PinState: null };

    internal static bool HasChanges(OverviewDraft draft) => draft.Layout.Windows.Any(window =>
        draft.Source.Windows.SingleOrDefault(source => source.Id == window.Id)?.Bounds != window.Bounds);

    internal static bool TryBounds(double x, double y, double width, double height, out VirtualRect? bounds)
    {
        bounds = null;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height)
            || width < OverviewGeometry.MinimumWidth || height < OverviewGeometry.MinimumHeight
            || !double.IsFinite(x + width) || !double.IsFinite(y + height) || x + width <= x || y + height <= y) return false;
        bounds = new(new(x, y), new(width, height));
        return true;
    }

    internal static IReadOnlyList<VirtualRect> Scene(IReadOnlyList<WindowPlacement> windows, CameraState source, DesktopTopology? topology)
    {
        var result = new List<VirtualRect>();
        if (topology?.TryGetVisibleWorldRegions(source, out var regions) == true) result.AddRange(regions!);
        foreach (var window in windows)
            if (OverviewGeometry.TryDisplayBounds(window, source, out var bounds)) result.Add(bounds!);
        return result;
    }

    internal static bool TryFit(IReadOnlyList<VirtualRect> scene, ScreenSize viewport, CameraState source, out CameraState? view)
    {
        view = null;
        if (scene.Count == 0) { view = new(source.Position, 1); return true; }
        var left = scene.Min(r => r.Position.X); var top = scene.Min(r => r.Position.Y);
        var right = scene.Max(r => r.Position.X + r.Size.Width); var bottom = scene.Max(r => r.Position.Y + r.Size.Height);
        var width = right - left; var height = bottom - top;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return false;
        var padding = Math.Min(32, Math.Min(viewport.Width, viewport.Height) / 4);
        var zoom = Math.Min(1, Math.Min((viewport.Width - 2 * padding) / width, (viewport.Height - 2 * padding) / height));
        if (!double.IsFinite(zoom) || zoom <= 0) return false;
        var x = left + width / 2 - viewport.Width / (2 * zoom); var y = top + height / 2 - viewport.Height / (2 * zoom);
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        view = new(new(x, y), zoom); return true;
    }

    internal static CameraState? CenterView(VirtualPoint center, ScreenSize viewport, CameraState current)
    {
        var x = center.X - viewport.Width / (2 * current.Zoom); var y = center.Y - viewport.Height / (2 * current.Zoom);
        return double.IsFinite(x) && double.IsFinite(y) ? new(new(x, y), current.Zoom) : null;
    }
}
