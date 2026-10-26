namespace InfiniteDesktopComposer.Application.Persistence;

/// <summary>Per-user registration. Writing is an explicit user action, never a startup reconciliation.</summary>
public interface IAutostartService
{
    bool IsEnabled { get; }
    /// <summary>The application's owned registration exists, including one targeting a previous executable location.</summary>
    bool HasRegistration { get; }
    void SetEnabled(bool enabled);
}
