namespace InfiniteDesktopComposer.Application.Persistence;

/// <summary>Per-user registration. Writing is an explicit user action, never a startup reconciliation.</summary>
public interface IAutostartService
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}
