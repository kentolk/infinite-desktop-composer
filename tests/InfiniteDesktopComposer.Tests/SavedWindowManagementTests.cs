using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class SavedWindowManagementTests
{
    [Theory]
    [InlineData(SavedWindowState.Normal)]
    [InlineData(SavedWindowState.Minimized)]
    [InlineData(SavedWindowState.Maximized)]
    public async Task SavedRestoreKeepsPersistentIdAndDurableOriginalBeforeStateOrGeometry(SavedWindowState state)
    {
        await using var f = await Fixture.Create(state);
        var original = f.Platform.Inner.Bounds;
        Assert.Equal(MotionOutcome.Applied, (await f.Restore()).Outcome);
        await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(f.Saved.Id, Assert.Single(f.Engine.Snapshot.ManagedWindowIds));
        Assert.Equal(f.Saved.Id, Assert.Single(f.Controller.Snapshot.Session.Windows).Id);
        Assert.Equal(original, Assert.Single(f.Journal.Document!.PendingEntries).OriginalScreenBounds);
        Assert.Equal(state, f.Platform.Inner.State);
        Assert.True(f.Log.IndexOf("durable") < f.Log.IndexOf("saved-state"));
        if (state == SavedWindowState.Normal) Assert.Equal(new PixelRect(600, 350, 1000, 600), f.Platform.Inner.Bounds);
        await f.Engine.RestoreAsync(false, TestContext.Current.CancellationToken);
        Assert.Equal(original, f.Platform.Inner.Bounds);
    }

    [Fact]
    public async Task AFailedUnboundRecoveryIdentityCannotBeRecapturedByAnotherSavedId()
    {
        await using var f = await Fixture.Create();
        f.Platform.FreshCaptureIdentity = true; f.Platform.Fail = true; f.Platform.PartialFail = true;
        var original = f.Platform.Inner.Bounds;
        Assert.Equal(MotionOutcome.VerificationFailed, (await f.Restore()).Outcome);
        var other = new WindowPlacement(Guid.NewGuid(), f.Saved.WorkspaceId, f.Saved.MatchRule, new(new(800, 450), f.Saved.Bounds.Size));
        var current = f.Controller.Snapshot;
        f.Controller.Dispatch(new ReplaceManagedWindows(current.Version, f.Saved.WorkspaceId, [f.Saved, other]));
        f.Platform.Fail = false;
        var second = await f.Engine.RestoreSavedWindowAsync(other, Fixture.Selection, f.Controller.Snapshot.InputRevision, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(MotionOutcome.Blocked, second.Outcome);
        Assert.Equal(1, f.Platform.Inner.Captures);
        Assert.Single(f.Journal.Document!.PendingEntries);
        await f.Engine.RestoreAsync(false, TestContext.Current.CancellationToken);
        Assert.Equal(original, f.Platform.Inner.Bounds);
    }

    [Fact]
    public async Task NewManualEnrollmentCannotRecaptureAnUnboundRecoveryIdentity()
    {
        await using var f = await Fixture.Create();
        f.Platform.FreshCaptureIdentity = true; f.Platform.Fail = true; f.Platform.PartialFail = true;
        Assert.Equal(MotionOutcome.VerificationFailed, (await f.Restore()).Outcome);
        f.Platform.Fail = false;
        Assert.Equal(MotionOutcome.Blocked, Assert.Single(await f.Engine.ManageAsync([Fixture.Selection], TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(1, f.Platform.Inner.Captures);
        Assert.Single(f.Journal.Document!.PendingEntries);
    }

    [Fact]
    public async Task AnExistingSavedBindingStillRequiresExactSelectionIdentity()
    {
        await using var f = await Fixture.Create();
        Assert.Equal(MotionOutcome.Applied, (await f.Restore()).Outcome);
        Assert.Equal(MotionOutcome.IdentityMismatch, (await f.Engine.RestoreSavedWindowAsync(f.Saved,
            new(1, 20, "fixture.exe", "fixture"), f.Controller.Snapshot.InputRevision, cancellationToken: TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task JournalFailureDoesNotMoveOrBindAndReleasesUncommittedNonce()
    {
        await using var f = await Fixture.Create(); f.Journal.Fail = true;
        Assert.Equal(MotionOutcome.JournalFailure, (await f.Restore()).Outcome);
        Assert.DoesNotContain("saved-state", f.Log);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
        Assert.Contains("release", f.Log);
    }

    [Fact]
    public async Task FailedNativeRestoreKeepsOriginalObligationAndRetryUsesSameIdentity()
    {
        await using var f = await Fixture.Create(); f.Platform.Fail = true;
        Assert.Equal(MotionOutcome.NativeFailure, (await f.Restore()).Outcome);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
        var entry = Assert.Single(f.Journal.Document!.PendingEntries);
        f.Platform.Fail = false;
        Assert.Equal(MotionOutcome.Applied, (await f.Restore()).Outcome);
        Assert.Equal(entry, Assert.Single(f.Journal.Document.PendingEntries));
        Assert.Equal(1, f.Platform.Inner.Captures);
    }

    [Fact]
    public async Task NewInputDuringJournalWriteDefeatsNativeAdmissionButKeepsDurableRecovery()
    {
        await using var f = await Fixture.Create();
        f.Journal.WriteGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoring = f.Restore();
        await f.Journal.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        f.Journal.WriteGate.TrySetResult();
        Assert.Equal(MotionOutcome.Cancelled, (await restoring).Outcome);
        Assert.DoesNotContain("saved-state", f.Log);
        Assert.Single(f.Journal.Document!.PendingEntries);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
    }

    [Fact]
    public async Task RecoveryAndWrongSourceRejectBeforeCapture()
    {
        await using var f = await Fixture.Create();
        Assert.Equal(MotionOutcome.Conflict, (await f.Engine.RestoreSavedWindowAsync(f.Saved.Move(new(new(1, 2), new(300, 200))),
            Fixture.Selection, f.Controller.Snapshot.InputRevision, cancellationToken: TestContext.Current.CancellationToken)).Outcome);
        f.Engine.RequestRecovery();
        Assert.Equal(MotionOutcome.Blocked, (await f.Restore()).Outcome);
        Assert.Equal(0, f.Platform.Inner.Captures);
    }

    [Fact]
    public async Task PersistedSuspendedAnchorReturnsAtOriginalPositionAndSize()
    {
        await using var f = await Fixture.Create();
        f.Platform.Inner.Topology = LifecycleManagementTests.Topology(false);
        var pin = new SavedMonitorPin(f.Saved.Id, new("monitor-B", new(280, 140, 880, 540)), true);
        Assert.Equal(MotionOutcome.Applied, (await f.Restore(pin)).Outcome);
        Assert.True(Assert.Single(await f.Engine.GetMonitorPinsAsync(TestContext.Current.CancellationToken)).Suspended);
        f.Platform.Inner.Topology = LifecycleManagementTests.Topology(true, -1920);
        f.Engine.NotifyLifecycleChanged(); await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(-1640, 140, -1040, 540), f.Platform.Inner.Bounds);
        Assert.Equal("monitor-B", Assert.Single(f.Controller.Snapshot.Session.Windows).PinState!.MonitorId);
    }

    [Fact]
    public async Task FarSavedWorldPositionUsesParkingWithoutOverwritingIntent()
    {
        await using var f = await Fixture.Create(bounds: new(new(100000, 20000), new(400, 250)));
        Assert.Equal(MotionOutcome.Applied, (await f.Restore()).Outcome);
        await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(f.Saved.Bounds, Assert.Single(f.Controller.Snapshot.Session.Windows).Bounds);
        Assert.False(f.Platform.Inner.Bounds.Intersects(new(0, 0, 1920, 1080)));
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public static WindowSelection Selection => new(1, 10, "fixture.exe", "fixture");
        public List<string> Log { get; } = [];
        public ComposerStateStore Store { get; } = ManagementTests.Store();
        public ComposerController Controller { get; }
        public SavedPlatform Platform { get; }
        public ManagementTests.Journal Journal { get; }
        public WindowManagementEngine Engine { get; }
        public WindowPlacement Saved { get; }
        private Fixture(SavedWindowState state, VirtualRect? bounds)
        {
            Controller = new(Store); Platform = new(Log); Journal = new(Log); Engine = new(Controller, Store, Platform, Journal);
            Saved = new(Guid.NewGuid(), Store.Snapshot.Session.Workspace.Id, new("fixture", "fixture.exe", "fixture"), bounds ?? new(new(600, 350), new(400, 250)), state);
        }
        public static async Task<Fixture> Create(SavedWindowState state = SavedWindowState.Normal, VirtualRect? bounds = null)
        {
            var f = new Fixture(state, bounds); await f.Engine.InitializeAsync(TestContext.Current.CancellationToken);
            f.Controller.Dispatch(new SwitchWorkspace(new(f.Store.Snapshot.Session.Workspace, f.Store.Snapshot.Session.Camera, [f.Saved])));
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken); f.Log.Clear(); return f;
        }
        public Task<MotionResult> Restore(SavedMonitorPin? pin = null) => Engine.RestoreSavedWindowAsync(Saved, Selection,
            Controller.Snapshot.InputRevision, pin, TestContext.Current.CancellationToken);
        public async ValueTask DisposeAsync() { Journal.Fail = false; Journal.WriteGate?.TrySetResult(); await Engine.DisposeAsync(); Controller.Dispose(); }
    }
    internal sealed class SavedPlatform(List<string> log) : IWindowMotionPlatform, ISavedWindowStatePlatform
    {
        public ManagementTests.Platform Inner { get; } = new(log);
        public bool Fail, PartialFail, FreshCaptureIdentity;
        public CaptureResult Capture(WindowSelection selection)
        {
            if (FreshCaptureIdentity) Inner.Identity = new(Guid.NewGuid(), Inner.Identity.HandleValue, Inner.Identity.ProcessId,
                Inner.Identity.ProcessCreationFileTimeUtc, Inner.Identity.ThreadId, Inner.Identity.ExecutablePath, Inner.Identity.ClassName);
            return Inner.Capture(selection);
        }
        public CaptureResult Observe(NativeWindowIdentity identity) => Inner.Observe(identity);
        public DesktopTopology ReadTopology() => Inner.ReadTopology();
        public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken) => Inner.MoveBatch(moves, cancellationToken);
        public MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup) => Inner.Restore(entry, topology, startup);
        public void ReleaseIdentity(NativeWindowIdentity identity) => Inner.ReleaseIdentity(identity);
        public MotionResult ApplySavedState(Guid windowId, NativeWindowIdentity identity, PixelRect target, SavedWindowState state, CancellationToken cancellationToken)
        {
            log.Add("saved-state");
            if (cancellationToken.IsCancellationRequested) return new(windowId, MotionOutcome.Cancelled);
            if (Fail)
            {
                if (PartialFail) { Inner.Bounds = target; return new(windowId, MotionOutcome.VerificationFailed, ObservedBounds: target); }
                return new(windowId, MotionOutcome.NativeFailure);
            }
            Inner.Bounds = target; Inner.State = state;
            return new(windowId, MotionOutcome.Applied, ObservedBounds: target);
        }
    }
}
