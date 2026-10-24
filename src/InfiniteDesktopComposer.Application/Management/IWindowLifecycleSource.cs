namespace InfiniteDesktopComposer.Application.Management;

/// <summary>Signals that live windows or displays should be read again; a signal grants no motion authority.</summary>
public interface IWindowLifecycleSource : IAsyncDisposable
{
    event EventHandler? Invalidated;
    Task StartAsync(CancellationToken cancellationToken = default);
}
