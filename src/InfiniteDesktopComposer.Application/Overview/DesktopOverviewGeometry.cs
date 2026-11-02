using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Application.Overview;

/// <summary>Physical-pixel geometry for the temporary desktop navigation surface.</summary>
public static class DesktopOverviewGeometry
{
    public static bool TryCreateView(PixelRect bounds, CameraState source, out CameraState? view)
    {
        ArgumentNullException.ThrowIfNull(source);
        view = null;
        return ValidBounds(bounds) && TryCamera(source.Position.X + bounds.Left, source.Position.Y + bounds.Top, 1, out view);
    }

    public static bool TryWheel(CameraState view, ScreenPoint pointer, int delta, out CameraState? result)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(pointer);
        result = null;
        if (!ValidZoom(view.Zoom) || delta == 0 ||
            !CoordinateTransform.TryScreenToWorld(pointer, view, new(0, 0), out var anchor)) return false;
        // Clamp the exponent before Exp so arbitrary coalesced wheel deltas cannot overflow.
        var exponent = Math.Log(view.Zoom) + delta / 120d * Math.Log(1.2);
        var zoom = exponent <= Math.Log(.02) ? .02 : exponent >= -1e-12 ? 1 : Math.Exp(exponent);
        return TryCamera(anchor!.X - pointer.X / zoom, anchor.Y - pointer.Y / zoom, zoom, out result);
    }

    public static bool TryPan(CameraState initial, ScreenPoint start, ScreenPoint pointer, out CameraState? result)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(pointer);
        result = null;
        if (!ValidZoom(initial.Zoom)) return false;
        var dx = (pointer.X - start.X) / initial.Zoom;
        var dy = (pointer.Y - start.Y) / initial.Zoom;
        return double.IsFinite(dx) && double.IsFinite(dy) &&
            TryCamera(initial.Position.X - dx, initial.Position.Y - dy, initial.Zoom, out result);
    }

    public static bool TryNormalCamera(PixelRect bounds, CameraState view, out CameraState? result)
    {
        ArgumentNullException.ThrowIfNull(view);
        result = null;
        return ValidBounds(bounds) && view.Zoom == 1 &&
            TryCamera(view.Position.X - bounds.Left, view.Position.Y - bounds.Top, 1, out result);
    }

    public static bool TryProject(WindowPlacement placement, PixelRect bounds, CameraState view, out ScreenRect? result)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(view);
        result = null;
        if (!ValidBounds(bounds) || !ValidZoom(view.Zoom)) return false;
        if (placement.PinState is not { } pin)
            return CoordinateTransform.TryWorldRectToScreen(placement.Bounds, view, new(0, 0), out result);
        // Pins belong to the physical screen plane, so neither view pan nor zoom touches them.
        var x = pin.Position.X - bounds.Left;
        var y = pin.Position.Y - bounds.Top;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        try { result = new(new(x, y), new(placement.Bounds.Size.Width, placement.Bounds.Size.Height)); }
        catch (ArgumentException) { return false; }
        return true;
    }

    private static bool ValidBounds(PixelRect bounds) => bounds.IsUsable && bounds.Width <= int.MaxValue && bounds.Height <= int.MaxValue;
    private static bool ValidZoom(double zoom) => double.IsFinite(zoom) && zoom is >= .02 and <= 1;
    private static bool TryCamera(double x, double y, double zoom, out CameraState? result)
    {
        result = null;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !ValidZoom(zoom)) return false;
        result = new(new(x, y), zoom);
        return true;
    }
}

/// <summary>A cancelled or accepted navigation can never emit another camera target.</summary>
public sealed class DesktopOverviewNavigation
{
    private readonly PixelRect bounds;

    public DesktopOverviewNavigation(PixelRect bounds, CameraState source)
    {
        if (!DesktopOverviewGeometry.TryCreateView(bounds, source, out var initial))
            throw new ArgumentException("A finite normal camera and usable desktop bounds are required.", nameof(bounds));
        this.bounds = bounds;
        View = initial!;
    }

    public CameraState View { get; private set; }
    public bool IsFinished { get; private set; }

    public bool TryWheel(ScreenPoint localPointer, int delta, bool gestureActive, out CameraState? accepted)
    {
        accepted = null;
        if (IsFinished || gestureActive || !DesktopOverviewGeometry.TryWheel(View, localPointer, delta, out var next)) return false;
        if (next!.Zoom == 1)
        {
            if (!DesktopOverviewGeometry.TryNormalCamera(bounds, next, out accepted)) return false;
            IsFinished = true;
        }
        View = next;
        return true;
    }

    public bool TryPan(CameraState initial, ScreenPoint start, ScreenPoint pointer)
    {
        if (IsFinished || initial.Zoom != View.Zoom || !DesktopOverviewGeometry.TryPan(initial, start, pointer, out var next)) return false;
        View = next!;
        return true;
    }

    public void Cancel() => IsFinished = true;
}
