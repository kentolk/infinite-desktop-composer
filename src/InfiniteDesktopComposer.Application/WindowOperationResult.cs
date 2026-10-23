namespace InfiniteDesktopComposer.Application;

public enum WindowOperationStatus { Succeeded, NotFound, AccessDenied, Failed }

/// <summary>Failure for one window is data, not a reason to abandon other windows in a workspace.</summary>
public sealed record WindowOperationResult
{
    public WindowOperationResult(Guid windowId, WindowOperationStatus status, string? detail = null)
    {
        WindowId = ContractGuard.Id(windowId, nameof(windowId));
        Status = ContractGuard.Defined(status, nameof(status));
        Detail = ContractGuard.OptionalText(detail, nameof(detail));
    }
    public Guid WindowId { get; }
    public WindowOperationStatus Status { get; }
    public string? Detail { get; }
}
