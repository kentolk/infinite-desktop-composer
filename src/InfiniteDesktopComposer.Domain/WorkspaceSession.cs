namespace InfiniteDesktopComposer.Domain;

/// <summary>Immutable snapshot; a window is accepted only in the workspace named by its WorkspaceId.</summary>
public sealed class WorkspaceSession
{
    public WorkspaceSession(WorkspaceIdentity workspace, PerMonitorCamera camera, IEnumerable<WindowPlacement> windows,
        ComposerMode mode = ComposerMode.Normal)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(windows);
        Workspace = workspace;
        Camera = camera;
        Mode = Guard.Defined(mode, nameof(mode));
        var snapshot = windows.ToArray();
        var ids = new HashSet<Guid>();
        foreach (var window in snapshot)
        {
            if (window is null || window.WorkspaceId != workspace.Id)
                throw new ArgumentException("Every window must belong to this workspace.", nameof(windows));
            if (!ids.Add(window.Id))
                throw new ArgumentException("Window identities must be unique within a workspace.", nameof(windows));
        }
        Windows = Array.AsReadOnly(snapshot);
    }

    public WorkspaceIdentity Workspace { get; }
    public PerMonitorCamera Camera { get; }
    public ComposerMode Mode { get; }
    public IReadOnlyList<WindowPlacement> Windows { get; }

    public WorkspaceSession WithCamera(PerMonitorCamera camera) => new(Workspace, camera, Windows, Mode);

    /// <summary>Replaces one monitor's camera; a null key replaces the fallback used by untracked monitors.</summary>
    public WorkspaceSession WithMonitorCamera(string? monitorKey, CameraState camera) =>
        new(Workspace, monitorKey is null ? Camera.WithFallback(camera) : Camera.With(monitorKey, camera), Windows, Mode);

    public WorkspaceSession WithMode(ComposerMode mode) => new(Workspace, Camera, Windows, mode);

    /// <summary>Replaces an existing window without changing its identity or allowing cross-workspace insertion.</summary>
    public WorkspaceSession WithWindow(WindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (placement.WorkspaceId != Workspace.Id)
            throw new ArgumentException("A replacement must belong to this workspace.", nameof(placement));
        if (!Windows.Any(w => w.Id == placement.Id))
            throw new KeyNotFoundException("The window does not belong to this session.");
        return new(Workspace, Camera, Windows.Select(w => w.Id == placement.Id ? placement : w), Mode);
    }
}
