using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Coordinates;

public static class CameraNavigation
{
    public static bool TryCenter(WindowPlacement placement, ProjectionMonitor monitor, CameraState current, out CameraState? target)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(current);
        target = null;
        if (placement.PinState is not null || placement.State != SavedWindowState.Normal) return false;

        var bounds = placement.Bounds;
        var width = bounds.Size.Width;
        var height = bounds.Size.Height;
        if (!RetainsExtent(bounds.Position.X, width) || !RetainsExtent(bounds.Position.Y, height)) return false;

        var workArea = monitor.WorkArea;
        var left = workArea.Left + (workArea.Size.Width - width) / 2;
        var top = workArea.Top + (workArea.Size.Height - height) / 2;
        var right = left + width;
        var bottom = top + height;
        var x = bounds.Position.X - left;
        var y = bounds.Position.Y - top;
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom) ||
            !double.IsFinite(x) || !double.IsFinite(y)) return false;

        var candidate = new CameraState(new(x, y), current.Zoom);
        var projection = WindowProjector.Project(placement, candidate, new([monitor]));
        if (projection.Status != WindowProjectionStatus.Visible || projection.Bounds is not { } screen ||
            projection.NativeBounds is not { } native ||
            !SamePhysicalEdge(left, screen.Left) || !SamePhysicalEdge(top, screen.Top) ||
            !SamePhysicalEdge(right, screen.Right) || !SamePhysicalEdge(bottom, screen.Bottom) ||
            !NativeSafe(native.Left) || !NativeSafe(native.Top) || !NativeSafe(native.Right) || !NativeSafe(native.Bottom))
            return false;

        var centerX = workArea.Left + workArea.Size.Width / 2;
        var centerY = workArea.Top + workArea.Size.Height / 2;
        if (Math.Abs((native.Left + native.Right) / 2.0 - centerX) > .5 ||
            Math.Abs((native.Top + native.Bottom) / 2.0 - centerY) > .5) return false;

        target = candidate;
        return true;
    }

    private static bool RetainsExtent(double origin, double extent)
    {
        var edge = origin + extent;
        return double.IsFinite(edge) && edge > origin && Math.Abs((edge - origin) - extent) <= 1e-7;
    }

    private static bool SamePhysicalEdge(double expected, double actual) => Math.Abs(expected - actual) <= 1e-7 &&
        Math.Round(expected, MidpointRounding.AwayFromZero) == Math.Round(actual, MidpointRounding.AwayFromZero);

    private static bool NativeSafe(int edge) => edge is >= -30000 and <= 30000;
}
