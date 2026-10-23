using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

public interface IWorkspaceManager
{
    Task<IReadOnlyList<WorkspaceIdentity>> ListAsync(CancellationToken cancellationToken);
    Task<WorkspaceSession> GetAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken);

    /// <summary>Startup retrieves only the last active workspace. Null means no saved workspace exists.</summary>
    Task<WorkspaceSession?> GetLastActiveAsync(CancellationToken cancellationToken);

    Task SaveAsync(WorkspaceSession session, CancellationToken cancellationToken);
    Task ActivateAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken);

    /// <summary>Atomically transfers ownership from source to target and clears pin state when their IDs differ.</summary>
    Task<WindowOperationResult> TransferWindowAsync(WorkspaceIdentity source, WorkspaceIdentity target, Guid windowId,
        CancellationToken cancellationToken);
}
