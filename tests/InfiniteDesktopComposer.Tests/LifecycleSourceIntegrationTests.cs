using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;

namespace InfiniteDesktopComposer.Tests;

public class LifecycleSourceIntegrationTests
{
    [Fact]
    public async Task SourceInvalidationQueuesFreshObservationAndDisposalUnsubscribes()
    {
        var log = new List<string>(); var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var source = new Source(); var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal, source);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, source.Starts);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.Bounds = new(400, 250, 900, 650); source.Raise();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(400, Assert.Single(controller.Snapshot.Session.Windows).Bounds.Position.X);
        await engine.DisposeAsync();
        Assert.Equal(0, source.Subscribers); Assert.Empty(journal.Document!.PendingEntries);
    }

    [Fact]
    public async Task SourceStartFailureDoesNotMarkReadableStartupJournalUnreadable()
    {
        var log = new List<string>(); var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var source = new Source { FailStart = true }; var platform = new ManagementTests.Platform(log);
        var journal = new ManagementTests.Journal(log) { Document = new(1, Guid.NewGuid(), store.Snapshot.Session.Workspace.Id,
            DateTimeOffset.UtcNow, store.Snapshot.Session.Camera.Fallback,
            [new(Guid.NewGuid(), platform.Identity, platform.Bounds, new(0, 1, 0, 0, 0, 0, platform.Bounds), Domain.SavedWindowState.Normal)]) };
        await using var engine = new WindowManagementEngine(controller, store, platform, journal, source);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagementState.RecoveryRequired, engine.Snapshot.State);
        var result = await engine.RestoreAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(result).Outcome);
        Assert.Empty(journal.Document!.PendingEntries);
    }

    [Fact]
    public async Task DisposeClosesMotionAdmissionBeforeWaitingForEventSourceTeardown()
    {
        var log = new List<string>(); var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var source = new Source { StopGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        var engine = new WindowManagementEngine(controller, store, platform, journal, source);
        try
        {
            await engine.InitializeAsync(TestContext.Current.CancellationToken);
            await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
            await engine.DrainAsync(TestContext.Current.CancellationToken);
            log.Clear(); var closing = engine.DisposeAsync().AsTask();
            await source.StopEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            ManagementTests.Pan(controller, 50); await engine.DrainAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain("move", log);
            source.StopGate.SetResult(); await closing;
            Assert.Empty(journal.Document!.PendingEntries); Assert.Equal(100, platform.Bounds.Left);
        }
        finally { source.StopGate.TrySetResult(); await engine.DisposeAsync(); }
    }

    [Fact]
    public async Task EventSourceTeardownFailureStillRestoresOriginalWindows()
    {
        var log = new List<string>(); var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var source = new Source { FailStop = true }; var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        var engine = new WindowManagementEngine(controller, store, platform, journal, source);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        ManagementTests.Pan(controller, 50); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(50, platform.Bounds.Left);
        await engine.DisposeAsync(); Assert.Equal(100, platform.Bounds.Left); Assert.Empty(journal.Document!.PendingEntries);
    }

    private sealed class Source : IWindowLifecycleSource
    {
        public event EventHandler? Invalidated;
        public int Starts;
        public int Subscribers => Invalidated?.GetInvocationList().Length ?? 0;
        public bool FailStart, FailStop;
        public TaskCompletionSource? StopGate;
        public TaskCompletionSource StopEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Raise() => Invalidated?.Invoke(this, EventArgs.Empty);
        public Task StartAsync(CancellationToken cancellationToken = default)
        { Starts++; if (FailStart) throw new IOException("event source unavailable"); return Task.CompletedTask; }
        public async ValueTask DisposeAsync()
        { StopEntered.TrySetResult(); if (StopGate is not null) await StopGate.Task; if (FailStop) throw new IOException("event source teardown"); }
    }
}
