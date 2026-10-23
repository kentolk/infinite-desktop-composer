namespace InfiniteDesktopComposer.Domain;

/// <summary>Finite limits for a future launcher. Does not launch a process or wait for a window.</summary>
public sealed record LaunchPolicy
{
    // Foundation defaults/caps are implementation assumptions, not numeric requirements from the source chat.
    public const int MaximumAttemptCount = 10;
    public static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumWindowWait = TimeSpan.FromMinutes(2);

    public LaunchPolicy(int maxAttempts, TimeSpan retryDelay, TimeSpan windowWaitTimeout)
    {
        if (maxAttempts is <= 0 or > MaximumAttemptCount)
            throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        if (retryDelay <= TimeSpan.Zero || retryDelay > MaximumRetryDelay)
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        if (windowWaitTimeout <= TimeSpan.Zero || windowWaitTimeout > MaximumWindowWait)
            throw new ArgumentOutOfRangeException(nameof(windowWaitTimeout));
        MaxAttempts = maxAttempts;
        RetryDelay = retryDelay;
        WindowWaitTimeout = windowWaitTimeout;
    }

    public int MaxAttempts { get; }
    public TimeSpan RetryDelay { get; }
    public TimeSpan WindowWaitTimeout { get; }

    /// <summary>Each launch attempt consumes one count, including failed starts; missing/disabled profiles never qualify.</summary>
    public bool AllowsAttempt(WindowPlacement placement, int completedAttempts)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentOutOfRangeException.ThrowIfNegative(completedAttempts);
        return placement.CanAutoLaunch && completedAttempts < MaxAttempts;
    }
}
