using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Application.Coordinates;

/// <summary>Immutable selected-window pin geometry at normal scale.</summary>
public static class WindowPinningGeometry
{
    public static bool TryPin(WindowPlacement placement, CameraState camera, string? persistentMonitorId, out WindowPlacement? pinned)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(camera);
        pinned = null;
        if (placement.PinState is not null)
        {
            pinned = placement;
            return true;
        }
        if (!CoordinateTransform.TryWorldRectToScreen(placement.Bounds, new(camera.Position, 1), new(0, 0), out var screen)) return false;
        if (!TryStableWorld(screen!, camera, out _)) return false;
        pinned = placement.Pin(new(screen!.Position, persistentMonitorId));
        return true;
    }

    public static bool TryUnpin(WindowPlacement placement, CameraState camera, out WindowPlacement? unpinned)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(camera);
        unpinned = null;
        if (placement.PinState is null)
        {
            unpinned = placement;
            return true;
        }
        ScreenRect screen;
        try
        {
            screen = new(placement.PinState.Position, new(placement.Bounds.Size.Width, placement.Bounds.Size.Height));
        }
        catch (ArgumentException)
        {
            return false;
        }
        if (!TryStableWorld(screen, camera, out var world)) return false;
        unpinned = placement.Unpin(world!.Position);
        return true;
    }


    private static bool TryStableWorld(ScreenRect screen, CameraState camera, out VirtualRect? world)
    {
        world = null;
        var normal = new CameraState(camera.Position, 1);
        if (!CoordinateTransform.TryScreenRectToWorld(screen, normal, new(0, 0), out var candidate) ||
            !CoordinateTransform.TryWorldRectToScreen(candidate!, normal, new(0, 0), out var projected)) return false;
        // Permit floating-point noise only when the physical rounded edges stay unchanged.
        if (!SameEdge(screen.Left, projected!.Left) || !SameEdge(screen.Top, projected.Top) ||
            !SameEdge(screen.Right, projected.Right) || !SameEdge(screen.Bottom, projected.Bottom)) return false;
        world = candidate;
        return true;
    }
    private static bool SameEdge(double before, double after) => Math.Abs(before - after) <= 1e-7 &&
        Math.Round(before, MidpointRounding.AwayFromZero) == Math.Round(after, MidpointRounding.AwayFromZero);
}
