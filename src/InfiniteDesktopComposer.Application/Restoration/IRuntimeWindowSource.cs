namespace InfiniteDesktopComposer.Application.Restoration;

/// <summary>Fresh discovery only; runtime tokens and HWNDs are never persisted or enrollment authority.</summary>
public interface IRuntimeWindowSource
{
    Task<IReadOnlyList<RuntimeWindow>> ReadAsync(CancellationToken cancellationToken);
}
