using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

/// <summary>Pure geometry proposals near the workspace camera; never applies physical screen coordinates to HWNDs.</summary>
public interface ISmartPlacementService
{
    /// <summary>
    /// Proposes finite world bounds for a new window against the supplied workspace layout.
    /// Caller first tries unique restored position, then user rules; safe fallback may overlap if no free region exists.
    /// </summary>
    IReadOnlyList<PlacementCandidate> Evaluate(WorkspaceSession session, VirtualSize requestedSize);
}
