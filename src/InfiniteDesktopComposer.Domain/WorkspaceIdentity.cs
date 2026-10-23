namespace InfiniteDesktopComposer.Domain;

/// <summary>A logical workspace, independent of Windows Virtual Desktop.</summary>
public sealed record WorkspaceIdentity
{
    public WorkspaceIdentity(Guid id, string name)
    {
        Id = Guard.Id(id, nameof(id));
        Name = Guard.Text(name, nameof(name));
    }
    public Guid Id { get; }
    public string Name { get; }
}
