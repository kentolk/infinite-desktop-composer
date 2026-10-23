using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

public enum RestoreWindowStatus
{
    Restored, NotFound, Ambiguous, LaunchDenied, LaunchFailed, TimedOut, AccessDenied, Failed
}

/// <summary>An isolated saved-window outcome; ambiguity or failure cannot accidentally create a runtime binding.</summary>
public sealed record WindowRestoreResult
{
    public WindowRestoreResult(Guid windowId, RestoreWindowStatus status, Guid? runtimeWindowId = null, string? detail = null)
    {
        WindowId = ContractGuard.Id(windowId, nameof(windowId));
        Status = ContractGuard.Defined(status, nameof(status));
        if (runtimeWindowId is { } id) ContractGuard.Id(id, nameof(runtimeWindowId));
        if ((status == RestoreWindowStatus.Restored) != (runtimeWindowId is not null))
            throw new ArgumentException("Only a successfully restored window has a runtime binding.");
        RuntimeWindowId = runtimeWindowId;
        Detail = ContractGuard.OptionalText(detail, nameof(detail));
    }

    public Guid WindowId { get; }
    public RestoreWindowStatus Status { get; }
    public Guid? RuntimeWindowId { get; }
    public string? Detail { get; }
}

/// <summary>Restoration may succeed for some windows while others fail; camera restoration is reported separately.</summary>
public sealed class WorkspaceRestoreResult
{
    public WorkspaceRestoreResult(WorkspaceIdentity workspace, bool cameraRestored, IEnumerable<WindowRestoreResult> windows)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(windows);
        Workspace = workspace;
        CameraRestored = cameraRestored;
        var snapshot = windows.ToArray();
        var ids = new HashSet<Guid>();
        foreach (var window in snapshot)
        {
            if (window is null || !ids.Add(window.WindowId))
                throw new ArgumentException("Each window must have one non-null restoration outcome.", nameof(windows));
        }
        Windows = Array.AsReadOnly(snapshot);
    }

    public WorkspaceIdentity Workspace { get; }
    public bool CameraRestored { get; }
    public IReadOnlyList<WindowRestoreResult> Windows { get; }
}
