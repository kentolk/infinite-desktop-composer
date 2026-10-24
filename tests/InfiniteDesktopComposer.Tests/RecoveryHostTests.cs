using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class RecoveryHostTests
{
    [Fact]
    public void ReadableRetainedJournalObligationCanBeRetriedFromBlockedUi()
    {
        Assert.True(RecoveryUiPolicy.CanRestore(new(ManagementState.JournalBlocked, [], [], 1)));
        Assert.False(RecoveryUiPolicy.CanRestore(new(ManagementState.JournalBlocked, [], [], 0)));
    }

    [Fact]
    public async Task RepeatedRecoveryRequestsQueueRestoreEvenWhenControllerPublishesNoChange()
    {
        var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var log = new List<string>(); var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        var queued = new Queue<Func<Task>>();
        var sink = new RecoveryCommandSink(new DirectSink(controller), engine.RequestRecovery,
            () => queued.Enqueue(async () => { await engine.RestoreAsync(); }));
        journal.Fail = true;
        sink.RequestRecovery();
        Assert.Single(queued); await queued.Dequeue()();
        Assert.Equal(ManagementState.JournalBlocked, engine.Snapshot.State);
        var version = controller.Snapshot.Version;
        journal.Fail = false;
        Assert.True(sink.TryPost(new RequestRecovery()));
        Assert.Equal(version, controller.Snapshot.Version);
        Assert.Single(queued); await queued.Dequeue()();
        Assert.Equal(ManagementState.Ready, engine.Snapshot.State);
        Assert.Equal(0, engine.Snapshot.PendingRecoveryCount);
    }

    [Fact]
    public async Task DecoratedEmergencyRetryCannotConfirmStartupRecovery()
    {
        var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var log = new List<string>(); var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        journal.Document = new(1, Guid.NewGuid(), store.Snapshot.Session.Workspace.Id, DateTimeOffset.UtcNow,
            new(new(0, 0), 1), [new(Guid.NewGuid(), platform.Identity, platform.Bounds,
                new(0, 1, 0, 0, 0, 0, platform.Bounds), SavedWindowState.Normal)]);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        var queued = new Queue<Func<Task>>();
        var sink = new RecoveryCommandSink(new DirectSink(controller), engine.RequestRecovery,
            () => queued.Enqueue(async () => { await engine.RestoreAsync(); }));
        sink.RequestRecovery(); await queued.Dequeue()();
        sink.RequestRecovery(); await queued.Dequeue()();
        Assert.Empty(log);
        Assert.Equal(1, engine.Snapshot.PendingRecoveryCount);
        Assert.Equal(ManagementState.RecoveryRequired, engine.Snapshot.State);
        await engine.RestoreAsync(true, TestContext.Current.CancellationToken);
        Assert.Contains("restore", log);
        Assert.Equal(0, engine.Snapshot.PendingRecoveryCount);
    }

    private sealed class DirectSink(ComposerController controller) : IComposerCommandSink
    {
        public bool TryPost(ComposerCommand command) => controller.Dispatch(command).Applied;
        public void RequestCancel(InputCancelReason reason) { }
        public void RequestRecovery() => controller.Dispatch(new RequestRecovery());
    }
}
