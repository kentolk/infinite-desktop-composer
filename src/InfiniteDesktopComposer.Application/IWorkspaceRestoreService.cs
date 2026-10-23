using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

public interface IWorkspaceRestoreService
{
    /// <summary>
    /// Restores camera, world bounds, saved state and per-window pins. Each HWND failure has its own outcome.
    /// Launch only missing windows with an explicitly allowed profile, under policy limits; ambiguity never binds or pins.
    /// The startup caller supplies only the last active session. Process launch does not restore application contents.
    /// </summary>
    Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceSession session, LaunchPolicy launchPolicy,
        CancellationToken cancellationToken);
}
