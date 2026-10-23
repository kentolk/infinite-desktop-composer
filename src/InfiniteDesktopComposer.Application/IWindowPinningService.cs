using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

/// <summary>Changes only the selected saved window in the explicit workspace, never sibling windows of its process.</summary>
public interface IWindowPinningService
{
    Task<WindowOperationResult> PinAsync(WorkspaceIdentity workspace, Guid windowId, PinState pinState,
        CancellationToken cancellationToken);

    /// <summary>The coordinate layer supplies the virtual position at unpin time.</summary>
    Task<WindowOperationResult> UnpinAsync(WorkspaceIdentity workspace, Guid windowId, VirtualPoint worldPosition,
        CancellationToken cancellationToken);
}
