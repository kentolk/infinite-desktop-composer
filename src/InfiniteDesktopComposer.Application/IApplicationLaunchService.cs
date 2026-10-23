using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

public interface IApplicationLaunchService
{
    /// <summary>
    /// Uses only the placement's enabled launch profile after infrastructure validation; enforces all policy limits
    /// and cancellation, passes separate argument tokens, never bypasses elevation or treats a window title as a command.
    /// Waits for a unique runtime window within the policy timeout. No implementation is included in phase 1.
    /// </summary>
    Task<LaunchResult> LaunchAsync(WindowPlacement placement, LaunchPolicy policy, CancellationToken cancellationToken);
}
