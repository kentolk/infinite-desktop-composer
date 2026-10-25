using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Application.Overview;

[Flags]
public enum OverviewResizeEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

public static class OverviewGeometry
{
    public const double MinimumWidth = 64;
    public const double MinimumHeight = 48;
    public const double GridSize = 20;

    /// <summary>Edits from the gesture's original rectangle; deltas are absolute world-unit deltas.</summary>
    public static bool TryEdit(VirtualRect initial, double dx, double dy, OverviewResizeEdges edges, bool snap, out VirtualRect? bounds)
    {
        ArgumentNullException.ThrowIfNull(initial);
        bounds = null;
        if (!Valid(initial) || !double.IsFinite(dx) || !double.IsFinite(dy) ||
            (edges & ~(OverviewResizeEdges.Left | OverviewResizeEdges.Top | OverviewResizeEdges.Right | OverviewResizeEdges.Bottom)) != 0 ||
            edges.HasFlag(OverviewResizeEdges.Left | OverviewResizeEdges.Right) ||
            edges.HasFlag(OverviewResizeEdges.Top | OverviewResizeEdges.Bottom)) return false;
        var left = initial.Position.X;
        var top = initial.Position.Y;
        var right = left + initial.Size.Width;
        var bottom = top + initial.Size.Height;
        if (edges == OverviewResizeEdges.None)
        {
            left += dx; top += dy;
            if (snap) { left = Snap(left); top = Snap(top); }
            right = left + initial.Size.Width; bottom = top + initial.Size.Height;
        }
        else
        {
            if (edges.HasFlag(OverviewResizeEdges.Left))
            {
                var moved = left + dx;
                if (!double.IsFinite(moved)) return false;
                left = Math.Min(snap ? Snap(moved) : moved, right - MinimumWidth);
            }
            if (edges.HasFlag(OverviewResizeEdges.Top))
            {
                var moved = top + dy;
                if (!double.IsFinite(moved)) return false;
                top = Math.Min(snap ? Snap(moved) : moved, bottom - MinimumHeight);
            }
            if (edges.HasFlag(OverviewResizeEdges.Right))
            {
                var moved = right + dx;
                if (!double.IsFinite(moved)) return false;
                right = Math.Max(snap ? Snap(moved) : moved, left + MinimumWidth);
            }
            if (edges.HasFlag(OverviewResizeEdges.Bottom))
            {
                var moved = bottom + dy;
                if (!double.IsFinite(moved)) return false;
                bottom = Math.Max(snap ? Snap(moved) : moved, top + MinimumHeight);
            }
        }
        var width = (edges & (OverviewResizeEdges.Left | OverviewResizeEdges.Right)) == 0 ? initial.Size.Width : right - left;
        var height = (edges & (OverviewResizeEdges.Top | OverviewResizeEdges.Bottom)) == 0 ? initial.Size.Height : bottom - top;
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height) ||
            width < MinimumWidth || height < MinimumHeight) return false;
        var candidate = new VirtualRect(new(left, top), new(width, height));
        if (!Valid(candidate) || !SameEdge(right, left + width) || !SameEdge(bottom, top + height)) return false;
        bounds = candidate;
        return true;
    }

    /// <summary>Pins are shown in the source normal camera plane, independent of its saved Overview zoom.</summary>
    public static bool TryDisplayBounds(WindowPlacement placement, CameraState sourceCamera, out VirtualRect? bounds)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(sourceCamera);
        bounds = null;
        if (placement.PinState is not { } pin)
        {
            if (!Valid(placement.Bounds)) return false;
            bounds = placement.Bounds;
            return true;
        }
        ScreenRect screen;
        try { screen = new(pin.Position, new(placement.Bounds.Size.Width, placement.Bounds.Size.Height)); }
        catch (ArgumentException) { return false; }
        var normal = new CameraState(sourceCamera.Position, 1);
        if (!CoordinateTransform.TryScreenRectToWorld(screen, normal, new(0, 0), out var world) ||
            !CoordinateTransform.TryWorldRectToScreen(world!, normal, new(0, 0), out var roundtrip) ||
            !SameEdge(screen.Left, roundtrip!.Left) || !SameEdge(screen.Top, roundtrip.Top) ||
            !SameEdge(screen.Right, roundtrip.Right) || !SameEdge(screen.Bottom, roundtrip.Bottom)) return false;
        bounds = world;
        return true;
    }

    /// <summary>Fits display rectangles with physical-pixel padding; never enlarges them above native scale.</summary>
    public static bool TryFit(IReadOnlyList<WindowPlacement> windows, CameraState sourceCamera, ScreenSize viewport, out CameraState? view)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(sourceCamera);
        ArgumentNullException.ThrowIfNull(viewport);
        view = null;
        if (windows.Count == 0) { view = new(sourceCamera.Position, 1); return true; }
        var rectangles = new List<VirtualRect>(windows.Count);
        foreach (var window in windows)
        {
            if (window is null || !TryDisplayBounds(window, sourceCamera, out var bounds)) return false;
            rectangles.Add(bounds!);
        }
        var left = rectangles.Min(r => r.Position.X);
        var top = rectangles.Min(r => r.Position.Y);
        var right = rectangles.Max(r => r.Position.X + r.Size.Width);
        var bottom = rectangles.Max(r => r.Position.Y + r.Size.Height);
        var width = right - left;
        var height = bottom - top;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return false;
        var padding = Math.Min(32, Math.Min(viewport.Width, viewport.Height) / 4);
        var zoom = Math.Min(1, Math.Min((viewport.Width - 2 * padding) / width, (viewport.Height - 2 * padding) / height));
        if (!double.IsFinite(zoom) || zoom <= 0) return false;
        var x = left + width / 2 - viewport.Width / (2 * zoom);
        var y = top + height / 2 - viewport.Height / (2 * zoom);
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        var candidate = new CameraState(new(x, y), zoom);
        foreach (var rectangle in rectangles)
        {
            if (!CoordinateTransform.TryWorldRectToScreen(rectangle, candidate, new(0, 0), out var screen) ||
                screen!.Left < padding - 1e-7 || screen.Top < padding - 1e-7 ||
                screen.Right > viewport.Width - padding + 1e-7 || screen.Bottom > viewport.Height - padding + 1e-7) return false;
        }
        view = candidate;
        return true;
    }

    private static double Snap(double value) => Math.Round(value / GridSize, MidpointRounding.AwayFromZero) * GridSize;
    private static bool Valid(VirtualRect rectangle) =>
        double.IsFinite(rectangle.Position.X + rectangle.Size.Width) && rectangle.Position.X + rectangle.Size.Width > rectangle.Position.X &&
        double.IsFinite(rectangle.Position.Y + rectangle.Size.Height) && rectangle.Position.Y + rectangle.Size.Height > rectangle.Position.Y;
    private static bool SameEdge(double first, double second) => Math.Abs(first - second) <= 1e-7 &&
        Math.Round(first, MidpointRounding.AwayFromZero) == Math.Round(second, MidpointRounding.AwayFromZero);
}
