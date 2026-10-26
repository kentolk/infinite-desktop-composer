using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Placement;

public static class PlacementResolver
{
    public static PlacementCandidate? Resolve(WorkspaceSession session, VirtualSize size, DesktopTopology topology,
        VirtualRect? uniqueRestored = null, VirtualRect? userRule = null)
    {
        ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(size); ArgumentNullException.ThrowIfNull(topology);
        if (uniqueRestored is not null && ValidPreferred(uniqueRestored)) return new(uniqueRestored, PlacementSource.Restored, 0);
        if (userRule is not null && ValidPreferred(userRule)) return new(userRule, PlacementSource.UserRule, 0);
        return new SmartPlacementService(topology).Evaluate(session, size).FirstOrDefault();
    }

    internal static bool ValidPreferred(VirtualRect bounds)
    {
        var right = bounds.Position.X + bounds.Size.Width; var bottom = bounds.Position.Y + bounds.Size.Height;
        return double.IsFinite(right) && double.IsFinite(bottom) && right > bounds.Position.X && bottom > bounds.Position.Y &&
            Math.Abs((right - bounds.Position.X) - bounds.Size.Width) <= 1e-7 && Math.Abs((bottom - bounds.Position.Y) - bounds.Size.Height) <= 1e-7;
    }
}
