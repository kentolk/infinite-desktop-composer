namespace InfiniteDesktopComposer.Domain;

/// <summary>Separate immutable Overview layout. Editing a draft never applies HWND changes or mutates its source.</summary>
public sealed class OverviewDraft
{
    public OverviewDraft(WorkspaceSession source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Source = source;
        Id = Guid.NewGuid();
        Layout = new WorkspaceSession(source.Workspace, source.Camera, source.Windows, source.Mode);
    }

    private OverviewDraft(Guid id, WorkspaceSession source, WorkspaceSession layout)
    {
        Id = id;
        Source = source;
        Layout = layout;
    }

    public WorkspaceSession Source { get; }
    public Guid Id { get; }
    public WorkspaceSession Layout { get; }

    public OverviewDraft WithWindowBounds(Guid windowId, VirtualRect bounds)
    {
        Guard.Id(windowId, nameof(windowId));
        ArgumentNullException.ThrowIfNull(bounds);
        var window = Layout.Windows.SingleOrDefault(w => w.Id == windowId)
            ?? throw new KeyNotFoundException("The window does not belong to this draft.");
        return new(Id, Source, Layout.WithWindow(window.Move(bounds)));
    }

    public OverviewDraft WithCamera(CameraState camera) => new(Id, Source, Layout.WithCamera(camera));
}
