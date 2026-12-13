using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class LifecycleManagementTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExternalDragAtStationaryCameraImmediatelyUpdatesWorldAndNextPanHasNoSnapback()
    {
        await using var f = await Fixture.Create();
        f.Platform.Bounds = new(420, 240, 1020, 640);
        await f.Notify();
        var placement = Assert.Single(f.Controller.Snapshot.Session.Windows);
        Assert.Equal(new VirtualPoint(420, 240), placement.Bounds.Position);
        Assert.Equal(new VirtualSize(600, 400), placement.Bounds.Size);
        Assert.DoesNotContain("move", f.Log);
        ManagementTests.Pan(f.Controller, 25); await f.Engine.DrainAsync(Token);
        Assert.Equal(new PixelRect(395, 240, 995, 640), f.Platform.Bounds);
        Assert.Equal(f.Original, Assert.Single(f.Journal.Document!.PendingEntries));
    }

    [Theory]
    [InlineData(SavedWindowState.Minimized)]
    [InlineData(SavedWindowState.Maximized)]
    public async Task NonNormalStateIsSynchronizedWithoutPositioningOrForcingRestore(SavedWindowState state)
    {
        await using var f = await Fixture.Create();
        f.Platform.State = state; await f.Notify();
        Assert.Equal(state, Assert.Single(f.Controller.Snapshot.Session.Windows).State);
        ManagementTests.Pan(f.Controller, 100); await f.Engine.DrainAsync(Token);
        Assert.DoesNotContain("move", f.Log);
        f.Platform.State = SavedWindowState.Normal; f.Platform.Bounds = new(600, 260, 1100, 660);
        await f.Notify();
        Assert.Equal(SavedWindowState.Normal, Assert.Single(f.Controller.Snapshot.Session.Windows).State);
        Assert.Equal(new PixelRect(600, 260, 1100, 660), f.Platform.Bounds);
        ManagementTests.Pan(f.Controller, 20); await f.Engine.DrainAsync(Token);
        Assert.Equal(580, f.Platform.Bounds.Left);
    }

    [Fact]
    public async Task DelayedOwnEventsAndBurstsReadCurrentBoundsWithoutDrift()
    {
        await using var f = await Fixture.Create();
        ManagementTests.Pan(f.Controller, 40); await f.Engine.DrainAsync(Token);
        var model = Assert.Single(f.Controller.Snapshot.Session.Windows);
        f.Log.Clear();
        for (var i = 0; i < 1000; i++) Notify(f.Engine);
        await f.Engine.DrainAsync(Token);
        Assert.Equal(model, Assert.Single(f.Controller.Snapshot.Session.Windows));
        Assert.Equal(60, f.Platform.Bounds.Left); Assert.DoesNotContain("move", f.Log);
    }

    [Fact]
    public async Task DisconnectFloatsVisiblyThenReconnectRepinsAtOriginalRelativeBounds()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        var id = f.Original.WindowId;
        Assert.Equal(MotionOutcome.Applied, (await f.Engine.SetPinnedAsync(id, true, Token)).Outcome);
        f.Platform.Topology = Topology(false); await f.Notify();
        Assert.Null(Assert.Single(f.Controller.Snapshot.Session.Windows).PinState);
        Assert.True(f.Platform.Bounds.Intersects(new(0, 0, 1920, 1040)));
        var freed = f.Platform.Bounds;
        ManagementTests.Pan(f.Controller, 50); await f.Engine.DrainAsync(Token);
        Assert.Equal(freed.Left - 50, f.Platform.Bounds.Left);
        f.Platform.Bounds = new(300, 300, 900, 700); await f.Notify();
        f.Platform.Topology = Topology(true, -1920); await f.Notify();
        var pin = Assert.Single(f.Controller.Snapshot.Session.Windows).PinState;
        Assert.NotNull(pin); Assert.Equal("monitor-B", pin.MonitorId);
        Assert.Equal(new PixelRect(-1640, 140, -1040, 540), f.Platform.Bounds);
        ManagementTests.Pan(f.Controller, 100); await f.Engine.DrainAsync(Token);
        Assert.Equal(-1640, f.Platform.Bounds.Left);
        Assert.Equal(f.Original, Assert.Single(f.Journal.Document!.PendingEntries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitUnpinOrRepinWhileSuspendedCancelsOriginalReturn(bool repin)
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        var id = f.Original.WindowId;
        await f.Engine.SetPinnedAsync(id, true, Token);
        f.Platform.Topology = Topology(false); await f.Notify();
        await f.Engine.SetPinnedAsync(id, repin, Token); await f.Engine.DrainAsync(Token);
        var before = f.Platform.Bounds;
        f.Platform.Topology = Topology(true); await f.Notify();
        Assert.Equal(before, f.Platform.Bounds);
        var pin = Assert.Single(f.Controller.Snapshot.Session.Windows).PinState;
        if (repin) Assert.Equal("monitor-A", pin!.MonitorId); else Assert.Null(pin);
    }

    [Fact]
    public async Task ReconnectWhileMinimizedDefersReturnUntilNormalWithoutLosingAnchor()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Platform.State = SavedWindowState.Minimized;
        f.Platform.Topology = Topology(false); await f.Notify();
        Assert.Null(Assert.Single(f.Controller.Snapshot.Session.Windows).PinState);
        f.Platform.Topology = Topology(true); await f.Notify();
        Assert.DoesNotContain("move", f.Log);
        f.Platform.State = SavedWindowState.Normal; f.Platform.Bounds = new(300, 200, 900, 600);
        await f.Notify();
        Assert.Equal(new PixelRect(2200, 140, 2800, 540), f.Platform.Bounds);
        Assert.NotNull(Assert.Single(f.Controller.Snapshot.Session.Windows).PinState);
    }

    [Fact]
    public async Task MonitorOriginChangeMovesPinWithDeviceAndExternalPinnedDragUpdatesAnchor()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Platform.Bounds = new(2300, 220, 2900, 620); await f.Notify();
        f.Platform.Topology = Topology(true, -1920); await f.Notify();
        Assert.Equal(new PixelRect(-1540, 220, -940, 620), f.Platform.Bounds);
    }

    [Fact]
    public async Task LostIdentityRemovesActiveBindingButRetainsDurableRecoveryObligation()
    {
        await using var f = await Fixture.Create();
        f.Platform.ObservationOutcome = MotionOutcome.IdentityMismatch; await f.Notify();
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
        Assert.Empty(f.Controller.Snapshot.Session.Windows);
        Assert.Equal(f.Original, Assert.Single(f.Journal.Document!.PendingEntries));
        ManagementTests.Pan(f.Controller, 20); await f.Engine.DrainAsync(Token);
        Assert.DoesNotContain("move", f.Log);
    }

    [Fact]
    public async Task RecoveryLatchBlocksPendingLifecycleMotion()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Engine.RequestRecovery(); f.Platform.Topology = Topology(false);
        await f.Notify(); Assert.DoesNotContain("move", f.Log);
        Assert.Equal(f.Original, Assert.Single(f.Journal.Document!.PendingEntries));
    }

    [Fact]
    public async Task ExternalPinnedDragAcrossMonitorsChangesAssociationWithoutSnapback()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Platform.Bounds = new(300, 200, 900, 600); await f.Notify();
        Assert.Equal(new PixelRect(300, 200, 900, 600), f.Platform.Bounds);
        Assert.Equal("monitor-A", Assert.Single(f.Controller.Snapshot.Session.Windows).PinState!.MonitorId);
        Assert.DoesNotContain("move", f.Log);
        f.Platform.Topology = Topology(false); await f.Notify();
        Assert.Empty(f.Engine.Snapshot.SuspendedPins);
    }

    [Fact]
    public async Task RemovingSuspendedPlacementClearsRuntimeReturnAndPublishedBinding()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Platform.Topology = Topology(false); await f.Notify();
        Assert.Single(f.Engine.Snapshot.SuspendedPins);
        f.Controller.Dispatch(new ReplaceManagedWindows(f.Controller.Snapshot.Version, f.Controller.Snapshot.Session.Workspace.Id, []));
        await f.Engine.DrainAsync(Token);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds); Assert.Empty(f.Engine.Snapshot.SuspendedPins);
        f.Log.Clear(); f.Platform.Topology = Topology(true); await f.Notify();
        Assert.DoesNotContain("move", f.Log);
    }

    [Fact]
    public async Task WorkspaceSwitchRestoresOldWindowsAndCancelsSuspendedReturn()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        var original = f.Original;
        await f.Engine.SetPinnedAsync(original.WindowId, true, Token);
        f.Platform.Topology = Topology(false); await f.Notify();
        var target = new WorkspaceSession(new(Guid.NewGuid(), "target"), new CameraState(new(1000, 500), 1), []);
        Assert.True((await f.Engine.SwitchWorkspaceAsync(target, Token)).Applied);
        Assert.Equal(target.Workspace, f.Controller.Snapshot.Session.Workspace);
        Assert.Empty(f.Journal.Document!.PendingEntries); Assert.Empty(f.Engine.Snapshot.SuspendedPins);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
    }

    [Fact]
    public async Task ConfirmedClosedLifetimeRetiresRecoveryObligationDurably()
    {
        await using var f = await Fixture.Create();
        f.Platform.ObservationOutcome = MotionOutcome.NotFound; f.Platform.LifetimeClosed = true;
        await f.Notify();
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds); Assert.Empty(f.Journal.Document!.PendingEntries);
        Assert.Equal(0, f.Engine.Snapshot.PendingRecoveryCount);
        Assert.True(f.Log.IndexOf("durable") < f.Log.IndexOf("release"));
    }

    [Fact]
    public async Task ClosedLifetimeJournalFailurePreservesObligationAndBlocksMotion()
    {
        await using var f = await Fixture.Create();
        var before = f.Original;
        f.Platform.ObservationOutcome = MotionOutcome.NotFound; f.Platform.LifetimeClosed = true;
        f.Journal.Fail = true; await f.Notify();
        Assert.Equal(ManagementState.JournalBlocked, f.Engine.Snapshot.State);
        Assert.Equal(before, Assert.Single(f.Journal.Document!.PendingEntries));
        Assert.DoesNotContain("release", f.Log);
        ManagementTests.Pan(f.Controller, 20); await f.Engine.DrainAsync(Token);
        Assert.DoesNotContain("move", f.Log);
        f.Journal.Fail = false;
    }

    [Fact]
    public async Task LaterClosureProofRetiresDetachedJournalEntryWithoutNewManagedWindows()
    {
        await using var f = await Fixture.Create();
        f.Platform.ObservationOutcome = MotionOutcome.IdentityMismatch; await f.Notify();
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds); Assert.Single(f.Journal.Document!.PendingEntries);
        f.Platform.LifetimeClosed = true; await f.Notify();
        Assert.Empty(f.Journal.Document.PendingEntries); Assert.Equal(0, f.Engine.Snapshot.PendingRecoveryCount);
    }

    [Fact]
    public async Task IncompleteMonitorIdentityReadCannotInventADeviceDisconnection()
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Platform.Topology = new(Topology(true).Monitors.Select(m => new ProjectionMonitor(m.RuntimeId, m.Bounds, m.WorkArea, m.IsPrimary)));
        await f.Notify();
        Assert.NotNull(Assert.Single(f.Controller.Snapshot.Session.Windows).PinState);
        Assert.Empty(f.Engine.Snapshot.SuspendedPins); Assert.DoesNotContain("move", f.Log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedDuringRecoveryDoesNotLeaveAnUnresolvableJournalObligation(bool failFirstWrite)
    {
        await using var f = await Fixture.Create();
        f.Platform.ObservationOutcome = MotionOutcome.NotFound; f.Platform.RestoreOutcome = MotionOutcome.NotFound;
        f.Platform.LifetimeClosed = true; f.Engine.RequestRecovery();
        if (failFirstWrite)
        {
            var original = f.Original; f.Journal.Fail = true;
            await f.Engine.RestoreAsync(false, Token);
            Assert.Equal(ManagementState.JournalBlocked, f.Engine.Snapshot.State);
            Assert.Equal(original, Assert.Single(f.Journal.Document!.PendingEntries));
            Assert.DoesNotContain("release", f.Log); f.Journal.Fail = false;
        }
        await f.Engine.RestoreAsync(false, Token);
        Assert.Empty(f.Journal.Document!.PendingEntries); Assert.Equal(ManagementState.Ready, f.Engine.Snapshot.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinnedManualResizeDuringUnknownDeviceIdsIsNotUndoneWhenIdsReturn(bool crossMonitor)
    {
        await using var f = await Fixture.Create(new(2200, 140, 2800, 540));
        await f.Engine.SetPinnedAsync(f.Original.WindowId, true, Token);
        f.Platform.Topology = new(Topology(true).Monitors.Select(m => new ProjectionMonitor(m.RuntimeId, m.Bounds, m.WorkArea, m.IsPrimary)));
        await f.Notify();
        var changed = crossMonitor ? new PixelRect(300, 240, 940, 670) : new PixelRect(2300, 240, 2940, 670);
        f.Platform.Bounds = changed; await f.Notify();
        f.Log.Clear(); f.Platform.Topology = Topology(true); await f.Notify();
        Assert.Equal(changed, f.Platform.Bounds); Assert.DoesNotContain("move", f.Log);
        Assert.Equal(crossMonitor ? "monitor-A" : "monitor-B", Assert.Single(f.Controller.Snapshot.Session.Windows).PinState!.MonitorId);
        f.Platform.Topology = Topology(true, -1920); await f.Notify();
        Assert.Equal(crossMonitor ? changed : new PixelRect(-1540, 240, -900, 670), f.Platform.Bounds);
    }

    [Fact]
    public async Task ClosedStartupEntryRequiresConsentBeforeDurableAcknowledgement()
    {
        var log = new List<string>(); var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var platform = new ManagementTests.Platform(log) { LifetimeClosed = true, RestoreOutcome = MotionOutcome.NotFound };
        var journal = new ManagementTests.Journal(log) { Document = new(1, Guid.NewGuid(), store.Snapshot.Session.Workspace.Id,
            DateTimeOffset.UtcNow, store.Snapshot.Session.Camera.Fallback,
            [new(Guid.NewGuid(), platform.Identity, platform.Bounds, new(0, 1, 0, 0, 0, 0, platform.Bounds), SavedWindowState.Normal)]) };
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(Token);
        Assert.Equal(MotionOutcome.Blocked, Assert.Single(await engine.RestoreAsync(false, Token)).Outcome);
        Assert.Single(journal.Document.PendingEntries);
        await engine.RestoreAsync(true, Token);
        Assert.Empty(journal.Document.PendingEntries); Assert.Equal(ManagementState.Ready, engine.Snapshot.State);
        Assert.DoesNotContain("restore", log);
    }

    [Fact]
    public async Task UncertainNotFoundDuringRecoveryRetainsOriginalObligation()
    {
        await using var f = await Fixture.Create(); var original = f.Original;
        f.Platform.ObservationOutcome = MotionOutcome.NotFound; f.Platform.RestoreOutcome = MotionOutcome.NotFound;
        f.Platform.LifetimeClosed = false;
        await f.Engine.RestoreAsync(false, Token);
        Assert.Equal(original, Assert.Single(f.Journal.Document!.PendingEntries));
        Assert.Equal(ManagementState.RecoveryRequired, f.Engine.Snapshot.State);
        Assert.DoesNotContain("release", f.Log);
    }

    [Theory]
    [InlineData(SavedWindowState.Minimized)]
    [InlineData(SavedWindowState.Maximized)]
    public async Task ReturnToNormalPublishesManagementChangeWithoutNeedingCameraMovement(SavedWindowState state)
    {
        await using var f = await Fixture.Create();
        var published = new List<SavedWindowState>();
        f.Engine.Changed += (_, _) => published.Add(Assert.Single(f.Controller.Snapshot.Session.Windows).State);
        f.Platform.State = state; await f.Notify(); Assert.Equal(state, published[^1]);
        f.Platform.State = SavedWindowState.Normal; await f.Notify();
        Assert.Equal(SavedWindowState.Normal, published[^1]);
    }

    private static void Notify(WindowManagementEngine engine)
    {
        engine.NotifyLifecycleChanged();
    }

    internal static DesktopTopology Topology(bool secondary, int secondaryLeft = 1920) => new(
        new[] { new ProjectionMonitor("runtime-A", new(new(0, 0), new(1920, 1080)), new(new(0, 0), new(1920, 1040)), true, persistentId: "monitor-A") }
        .Concat(secondary ? [new ProjectionMonitor("runtime-B", new(new(secondaryLeft, 0), new(1920, 1080)), new(new(secondaryLeft, 0), new(1920, 1040)), persistentId: "monitor-B")] : []));

    private sealed class Fixture : IAsyncDisposable
    {
        public List<string> Log { get; } = [];
        public ComposerController Controller { get; }
        public ManagementTests.Platform Platform { get; }
        public ManagementTests.Journal Journal { get; }
        public WindowManagementEngine Engine { get; }
        public RecoveryEntry Original => Assert.Single(Journal.Document!.PendingEntries);
        private Fixture(PixelRect? bounds)
        {
            var store = ManagementTests.Store(); Controller = new(store);
            Platform = new(Log) { Topology = Topology(true) }; if (bounds is { } rect) Platform.Bounds = rect;
            Journal = new(Log); Engine = new(Controller, store, Platform, Journal);
        }
        public static async Task<Fixture> Create(PixelRect? bounds = null)
        {
            var f = new Fixture(bounds); await f.Engine.InitializeAsync(Token);
            await f.Engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], Token); await f.Engine.DrainAsync(Token);
            f.Log.Clear(); return f;
        }
        public async Task Notify() { LifecycleManagementTests.Notify(Engine); await Engine.DrainAsync(Token); }
        public async ValueTask DisposeAsync() { await Engine.DisposeAsync(); Controller.Dispose(); }
    }
}
