using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class ApplicationModelTests
{
    [Fact]
    public void Runtime_windows_require_a_live_handle_process_and_nonempty_runtime_token()
    {
        Assert.Throws<ArgumentException>(() => new RuntimeWindow(Guid.Empty, (nint)1, 10, "editor"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuntimeWindow(Guid.NewGuid(), nint.Zero, 10, "editor"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuntimeWindow(Guid.NewGuid(), (nint)1, 0, "editor"));
        Assert.Throws<ArgumentException>(() => new RuntimeWindow(Guid.NewGuid(), (nint)1, 10, " "));
    }

    [Fact]
    public void A_successful_launch_identifies_a_window_and_consumes_an_attempt()
    {
        var runtimeId = Guid.NewGuid();
        var result = new LaunchResult(LaunchStatus.WindowReady, 1, runtimeId);

        Assert.Equal(runtimeId, result.RuntimeWindowId);
        Assert.Throws<ArgumentException>(() => new LaunchResult(LaunchStatus.WindowReady, 1));
        Assert.Throws<ArgumentException>(() => new LaunchResult(LaunchStatus.WindowReady, 0, runtimeId));
        Assert.Throws<ArgumentException>(() => new LaunchResult(LaunchStatus.Denied, 0, runtimeId));
        Assert.Throws<ArgumentException>(() => new LaunchResult(LaunchStatus.Denied, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LaunchResult((LaunchStatus)99, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LaunchResult(LaunchStatus.Failed, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LaunchResult(LaunchStatus.Failed, int.MaxValue));
    }

    [Fact]
    public void Restore_reports_keep_success_and_failure_separate_and_own_their_snapshot()
    {
        var restoredId = Guid.NewGuid();
        var runtimeId = Guid.NewGuid();
        var failedId = Guid.NewGuid();
        var outcomes = new List<WindowRestoreResult>
        {
            new(restoredId, RestoreWindowStatus.Restored, runtimeId),
            new(failedId, RestoreWindowStatus.AccessDenied, detail: "Access denied by OS")
        };
        var result = new WorkspaceRestoreResult(new WorkspaceIdentity(Guid.NewGuid(), "Work"), true, outcomes);
        outcomes.Clear();

        Assert.Equal(2, result.Windows.Count);
        Assert.Equal(RestoreWindowStatus.Restored, result.Windows.Single(w => w.WindowId == restoredId).Status);
        Assert.Equal(RestoreWindowStatus.AccessDenied, result.Windows.Single(w => w.WindowId == failedId).Status);
        Assert.Throws<NotSupportedException>(() => ((IList<WindowRestoreResult>)result.Windows).Clear());
        Assert.Throws<ArgumentException>(() => new WindowRestoreResult(restoredId, RestoreWindowStatus.Restored));
        Assert.Throws<ArgumentException>(() => new WindowRestoreResult(failedId, RestoreWindowStatus.Ambiguous, runtimeId));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowRestoreResult(failedId, (RestoreWindowStatus)99));
        Assert.Throws<ArgumentException>(() => new WorkspaceRestoreResult(result.Workspace, true, [result.Windows[0], result.Windows[0]]));
    }
}
