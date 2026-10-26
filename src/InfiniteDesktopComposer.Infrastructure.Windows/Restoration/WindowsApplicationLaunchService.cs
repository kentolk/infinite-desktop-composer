using System.Diagnostics;
using System.Text.RegularExpressions;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Restoration;

public sealed class WindowsApplicationLaunchService : IApplicationLaunchService
{
    private readonly IRuntimeWindowSource source;
    private readonly IWindowMatchingService matcher;
    private readonly Func<ProcessStartInfo, Process?> start;

    public WindowsApplicationLaunchService(IRuntimeWindowSource source, IWindowMatchingService matcher)
        : this(source, matcher, Process.Start) { }

    internal WindowsApplicationLaunchService(IRuntimeWindowSource source, IWindowMatchingService matcher, Func<ProcessStartInfo, Process?> start)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
        this.start = start ?? throw new ArgumentNullException(nameof(start));
    }

    internal static ProcessStartInfo CreateStartInfo(LaunchProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.IsEnabled || !Path.IsPathFullyQualified(profile.ExecutablePath) ||
            !string.Equals(Path.GetExtension(profile.ExecutablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Launch requires an explicitly enabled, fully qualified executable profile.");
        var executable = Path.GetFullPath(profile.ExecutablePath);
        if (!File.Exists(executable)) throw new ArgumentException("The configured executable is missing.");
        var directory = profile.WorkingDirectory ?? Path.GetDirectoryName(executable)!;
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new ArgumentException("The configured working directory is unavailable.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetFullPath(directory) };
        foreach (var argument in profile.Arguments)
        {
            if (argument.Contains('\0')) throw new ArgumentException("Launch arguments cannot contain NUL.");
            info.ArgumentList.Add(argument);
        }
        return info;
    }

    public async Task<LaunchResult> LaunchAsync(WindowPlacement placement, LaunchPolicy policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(policy);
        cancellationToken.ThrowIfCancellationRequested();
        if (!placement.CanAutoLaunch) return new(LaunchStatus.Denied, 0, detail: "Automatic launch is not enabled for this saved window.");
        try { _ = CreateStartInfo(placement.LaunchProfile!); }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return new(LaunchStatus.Denied, 0, detail: error.Message); }

        var clock = Stopwatch.StartNew();
        var attempts = 0;
        var started = false;
        string? lastFailure = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = policy.WindowWaitTimeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) return new(LaunchStatus.TimedOut, attempts, detail: "No unique window was confirmed before the launch deadline.");
            IReadOnlyList<RuntimeWindow> windows;
            try { windows = await source.ReadAsync(cancellationToken).WaitAsync(remaining, cancellationToken).ConfigureAwait(false); }
            catch (TimeoutException) { return new(LaunchStatus.TimedOut, attempts, detail: "Runtime discovery exceeded the launch deadline."); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { return new(attempts == 0 ? LaunchStatus.Denied : LaunchStatus.Failed, attempts, detail: "Runtime discovery failed: " + error.Message); }
            WindowMatchResult match;
            try { match = matcher.Match(placement.MatchRule, windows); }
            catch (Exception error) when (error is WindowMatchIndeterminateException or RegexMatchTimeoutException)
            { return new(attempts == 0 ? LaunchStatus.Denied : LaunchStatus.Failed, attempts, detail: error.Message); }
            if (clock.Elapsed >= policy.WindowWaitTimeout) return new(LaunchStatus.TimedOut, attempts, detail: "Matching exceeded the launch deadline.");
            if (match.Status != WindowMatchStatus.NotFound)
            {
                if (match.Status == WindowMatchStatus.Unique && attempts > 0)
                    return new(LaunchStatus.WindowReady, attempts, match.UniqueWindowId);
                return new(attempts == 0 ? LaunchStatus.Denied : LaunchStatus.Failed, attempts,
                    detail: match.Status == WindowMatchStatus.Ambiguous ? "Matching became ambiguous; no further process is started." : "A window already exists; refresh matching before enrollment.");
            }
            if (!started)
            {
                if (!policy.AllowsAttempt(placement, attempts)) return new(LaunchStatus.Failed, attempts, detail: lastFailure ?? "Launch attempts exhausted.");
                ProcessStartInfo info;
                try { info = CreateStartInfo(placement.LaunchProfile!); }
                catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
                { return new(attempts == 0 ? LaunchStatus.Denied : LaunchStatus.Failed, attempts, detail: error.Message); }
                cancellationToken.ThrowIfCancellationRequested();
                attempts++;
                try
                {
                    // This synchronous OS admission cannot be undone after it starts. Disposing
                    // the Process handle never terminates the application on cancellation/timeout.
                    using var process = start(info);
                    started = process is not null;
                    if (!started) lastFailure = "Process start returned no process.";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (error is not OutOfMemoryException) { lastFailure = error.Message; }
                if (!started && attempts >= policy.MaxAttempts) return new(LaunchStatus.Failed, attempts, detail: lastFailure);
                if (started) continue;
            }
            remaining = policy.WindowWaitTimeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) continue;
            var delay = started ? TimeSpan.FromMilliseconds(100) : policy.RetryDelay;
            await Task.Delay(delay < remaining ? delay : remaining, cancellationToken).ConfigureAwait(false);
        }
    }
}
