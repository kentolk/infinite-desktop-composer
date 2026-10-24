using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Application.Coordinates;

public enum WindowProjectionStatus { Visible, Offscreen, NoMonitors, Unrepresentable }

public sealed class WindowProjection
{
    internal WindowProjection(WindowProjectionStatus status, ScreenRect? bounds, PixelRect? nativeBounds, IEnumerable<string> visibleMonitorIds, PinMonitorState pinMonitorState)
    {
        Status = status;
        Bounds = bounds;
        NativeBounds = nativeBounds;
        VisibleMonitorIds = Array.AsReadOnly(visibleMonitorIds.ToArray());
        PinMonitorState = pinMonitorState;
    }

    public WindowProjectionStatus Status { get; }
    public ScreenRect? Bounds { get; }
    public PixelRect? NativeBounds { get; }
    public IReadOnlyList<string> VisibleMonitorIds { get; }
    public PinMonitorState PinMonitorState { get; }
}

/// <summary>Calculates physical-pixel geometry without moving or activating native windows.</summary>
public static class WindowProjector
{
    public static WindowProjection Project(WindowPlacement placement, CameraState camera, DesktopTopology topology)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(topology);
        var pinState = placement.PinState is { } pin ? topology.GetPinMonitorState(pin) : PinMonitorState.Unspecified;
        ScreenRect? bounds;
        if (placement.PinState is { } saved)
        {
            try
            {
                bounds = new(saved.Position, new(placement.Bounds.Size.Width, placement.Bounds.Size.Height));
            }
            catch (ArgumentException)
            {
                return new(WindowProjectionStatus.Unrepresentable, null, null, [], pinState);
            }
        }
        else if (!CoordinateTransform.TryWorldRectToScreen(placement.Bounds, new(camera.Position, 1), new(0, 0), out bounds))
            return new(WindowProjectionStatus.Unrepresentable, null, null, [], pinState);
        if (topology.Monitors.Count == 0) return new(WindowProjectionStatus.NoMonitors, bounds, null, [], pinState);
        var visible = topology.Intersecting(bounds!).Select(m => m.RuntimeId).ToArray();
        if (visible.Length == 0) return new(WindowProjectionStatus.Offscreen, bounds, null, visible, pinState);
        if (!TryNative(bounds!, out var native)) return new(WindowProjectionStatus.Unrepresentable, bounds, null, visible, pinState);
        return new(WindowProjectionStatus.Visible, bounds, native, visible, pinState);
    }

    private static bool TryNative(ScreenRect bounds, out PixelRect? native)
    {
        native = null;
        var left = Math.Round(bounds.Left, MidpointRounding.AwayFromZero);
        var top = Math.Round(bounds.Top, MidpointRounding.AwayFromZero);
        var right = Math.Round(bounds.Right, MidpointRounding.AwayFromZero);
        var bottom = Math.Round(bounds.Bottom, MidpointRounding.AwayFromZero);
        if (!Safe(left) || !Safe(top) || !Safe(right) || !Safe(bottom)) return false;
        var width = right - left;
        var height = bottom - top;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue) return false;
        native = new((int)left, (int)top, (int)right, (int)bottom);
        return true;
    }

    private static bool Safe(double edge) => double.IsFinite(edge) && edge >= int.MinValue && edge <= int.MaxValue;
}
