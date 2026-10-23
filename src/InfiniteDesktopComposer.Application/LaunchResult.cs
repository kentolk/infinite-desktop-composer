using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

public enum LaunchStatus { WindowReady, Denied, Failed, TimedOut }

/// <summary>Starting a process alone is not WindowReady: that outcome also requires a uniquely matched window.</summary>
public sealed record LaunchResult
{
    public LaunchResult(LaunchStatus status, int attempts, Guid? runtimeWindowId = null, string? detail = null)
    {
        Status = ContractGuard.Defined(status, nameof(status));
        if (attempts is < 0 or > LaunchPolicy.MaximumAttemptCount)
            throw new ArgumentOutOfRangeException(nameof(attempts));
        if (runtimeWindowId is { } id) ContractGuard.Id(id, nameof(runtimeWindowId));
        if (status == LaunchStatus.WindowReady && (runtimeWindowId is null || attempts == 0))
            throw new ArgumentException("WindowReady requires a runtime window and at least one attempt.");
        if (status != LaunchStatus.WindowReady && runtimeWindowId is not null)
            throw new ArgumentException("An unsuccessful launch cannot bind a runtime window.");
        if (status == LaunchStatus.Denied && attempts != 0)
            throw new ArgumentException("Denied launch permission cannot consume a process-start attempt.");
        Attempts = attempts;
        RuntimeWindowId = runtimeWindowId;
        Detail = ContractGuard.OptionalText(detail, nameof(detail));
    }

    public LaunchStatus Status { get; }
    public int Attempts { get; }
    public Guid? RuntimeWindowId { get; }
    public string? Detail { get; }
}
