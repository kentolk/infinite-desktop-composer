using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class OverviewManagementTests
{
    [Fact]
    public async Task RequiredMoveThenEscapeHasNoNativeOrSourceEffects()
    {
        await using var f = await Fixture.Create();
        var source = f.Controller.Snapshot.Session;
        var journal = f.Journal.Document;
        var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000));
        Assert.Equal(new PixelRect(1000, 500, 1300, 700), f.Platform.Nodes[1].Bounds);
        Assert.Empty(f.Platform.Moves);
        Assert.Equal(source.Windows, f.Controller.Snapshot.Session.Windows);
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        await f.Drain();
        Assert.Equal(source.Windows, f.Controller.Snapshot.Session.Windows);
        Assert.Empty(f.Platform.Moves);
        Assert.Same(journal, f.Journal.Document);
    }

    [Fact]
    public async Task ApplyMovesAndResizesOnlyEditedWindowAndKeepsBeforeImage()
    {
        await using var f = await Fixture.Create(); var journal = f.Journal.Document;
        var open = await f.Open(); f.Edit(open, f.Id, new(1500, 800, 1900, 1040));
        var results = await f.Apply(open);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(results).Outcome);
        await f.Drain();
        Assert.Equal(new PixelRect(1500, 800, 1900, 1040), f.Platform.Nodes[1].Bounds);
        Assert.Equal(new PixelRect(100, 100, 400, 300), f.Platform.Nodes[2].Bounds);
        Assert.Single(f.Platform.Moves);
        Assert.Equal(ComposerMode.Normal, f.Controller.Snapshot.Mode);
        Assert.Same(journal, f.Journal.Document);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdjustedSelfParkingSizeRetainsDesiredWorldPosition(bool initiallyParked)
    {
        await using var f = await Fixture.Create();
        if (initiallyParked) { ManagementTests.Pan(f.Controller, 100000); await f.Drain(); }
        var open = await f.Open();
        var desired = new VirtualRect(new(initiallyParked ? 1500 : 100000, 800), new(400, 250));
        Assert.True(f.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, f.Id, desired)).Applied);
        f.Platform.Moves.Clear(); f.Platform.AdjustHandle = 1;
        Assert.Equal(MotionOutcome.VerificationFailed, Assert.Single(await f.Apply(open)).Outcome);
        var acknowledged = f.Platform.Nodes[1].Bounds;
        await f.Drain();
        var actual = f.Controller.Snapshot.Session.Windows[0].Bounds;
        Assert.Equal(desired.Position, actual.Position);
        Assert.Equal(new VirtualSize(410, 250), actual.Size);
        Assert.Equal(acknowledged, f.Platform.Nodes[1].Bounds);
        Assert.Single(f.Platform.Moves);
        f.Platform.AdjustHandle = 0;
        ManagementTests.Pan(f.Controller, initiallyParked ? -100000 : 100000); await f.Drain();
        Assert.Equal(new PixelRect(initiallyParked ? 1500 : 0, 800, initiallyParked ? 1910 : 410, 1050), f.Platform.Nodes[1].Bounds);
        Assert.Equal(desired.Position, f.Controller.Snapshot.Session.Windows[0].Bounds.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalMoveOrResizeIsConflictAndCannotJumpBack(bool resize)
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000));
        var external = resize ? new PixelRect(1000, 500, 1400, 750) : new PixelRect(700, 350, 1000, 550);
        f.Platform.Nodes[1].Bounds = external;
        Assert.Equal(MotionOutcome.Conflict, Assert.Single(await f.Apply(open)).Outcome);
        await f.Drain();
        Assert.Equal(external, f.Platform.Nodes[1].Bounds);
        Assert.Empty(f.Platform.Moves);
        Assert.Equal(external.Left, f.Controller.Snapshot.Session.Windows[0].Bounds.Position.X);
        Assert.Equal(external.Width, f.Controller.Snapshot.Session.Windows[0].Bounds.Size.Width);
    }

    [Theory]
    [InlineData(SavedWindowState.Minimized)]
    [InlineData(SavedWindowState.Maximized)]
    public async Task ChangedShowStateIsRefusedWithoutNormalization(SavedWindowState state)
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000)); f.Platform.Nodes[1].State = state;
        Assert.Equal(MotionOutcome.NonNormal, Assert.Single(await f.Apply(open)).Outcome);
        await f.Drain(); Assert.Equal(state, f.Controller.Snapshot.Session.Windows[0].State);
        Assert.Empty(f.Platform.Moves);
    }

    [Fact]
    public async Task ClosedSourceIsRefusedAndNeverAdoptsReplacement()
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000));
        f.Platform.Nodes.Remove(1);
        Assert.Equal(MotionOutcome.NotFound, Assert.Single(await f.Apply(open)).Outcome);
        await f.Drain(); Assert.Empty(f.Platform.Moves);
        Assert.DoesNotContain(f.Id, f.Engine.Snapshot.ManagedWindowIds);
    }

    [Fact]
    public async Task PerWindowFailureDoesNotDiscardSuccessfulSibling()
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000));
        f.Edit(open, f.SecondId, new(500, 200, 800, 400)); f.Platform.FailHandle = 2;
        var results = await f.Apply(open); await f.Drain();
        Assert.Contains(results, r => r.WindowId == f.Id && r.Outcome == MotionOutcome.Applied);
        Assert.Contains(results, r => r.WindowId == f.SecondId && r.Outcome == MotionOutcome.NativeFailure);
        Assert.Equal(1500, f.Platform.Nodes[1].Bounds.Left);
        Assert.Equal(100, f.Platform.Nodes[2].Bounds.Left);
        Assert.Equal(100, f.Controller.Snapshot.Session.Windows[1].Bounds.Position.X);
    }

    [Fact]
    public async Task NativeAdjustedSizeIsReportedAndReconciledWithoutReverseJump()
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1900, 1000)); f.Platform.AdjustHandle = 1;
        Assert.Equal(MotionOutcome.VerificationFailed, Assert.Single(await f.Apply(open)).Outcome);
        await f.Drain();
        Assert.Equal(410, f.Platform.Nodes[1].Bounds.Width);
        Assert.Equal(410, f.Controller.Snapshot.Session.Windows[0].Bounds.Size.Width);
        Assert.Single(f.Platform.Moves);
    }

    [Fact]
    public async Task ParkedNativeBaselineDoesNotReplaceDesiredWorld()
    {
        await using var f = await Fixture.Create();
        ManagementTests.Pan(f.Controller, 100000); await f.Drain();
        var source = f.Controller.Snapshot.Session.Windows[0]; var open = await f.Open();
        var target = source.Bounds with { };
        Assert.True(f.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, f.Id,
            new(new(source.Bounds.Position.X + 500, source.Bounds.Position.Y + 300), source.Bounds.Size))).Applied);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(await f.Apply(open)).Outcome); await f.Drain();
        Assert.Equal(target.Position.X + 500, f.Controller.Snapshot.Session.Windows[0].Bounds.Position.X);
        Assert.NotEqual(f.Platform.Nodes[1].Bounds.Left, f.Controller.Snapshot.Session.Windows[0].Bounds.Position.X);
    }

    [Fact]
    public async Task FailedUnmovedParkedApplyRetainsAuthoritativeWorldPosition()
    {
        await using var f = await Fixture.Create();
        ManagementTests.Pan(f.Controller, 100000); await f.Drain();
        var source = f.Controller.Snapshot.Session.Windows[0];
        var parked = f.Platform.Nodes[1].Bounds;
        var open = await f.Open();
        Assert.True(f.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, f.Id,
            new(new(source.Bounds.Position.X + 500, source.Bounds.Position.Y + 300), source.Bounds.Size))).Applied);
        f.Platform.FailHandle = 1;
        Assert.Equal(MotionOutcome.NativeFailure, Assert.Single(await f.Apply(open)).Outcome);
        await f.Drain();
        Assert.Equal(parked, f.Platform.Nodes[1].Bounds);
        Assert.Equal(source.Bounds, f.Controller.Snapshot.Session.Windows[0].Bounds);
        f.Platform.FailHandle = 0;
        ManagementTests.Pan(f.Controller, -100000); await f.Drain();
        Assert.Equal(new PixelRect(1000, 500, 1300, 700), f.Platform.Nodes[1].Bounds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalPinnedMoveBeforeOverviewRefreshesReturnAnchor(bool crossMonitor)
    {
        var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var platform = new ManagementTests.Platform([]) { Topology = LifecycleManagementTests.Topology(true) };
        await using var engine = new WindowManagementEngine(controller, store, platform, new ManagementTests.Journal([]));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var id = Assert.Single(engine.Snapshot.ManagedWindowIds);
        await engine.SetPinnedAsync(id, true, TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var moved = crossMonitor ? new PixelRect(2200, 240, 2700, 540) : new PixelRect(500, 240, 1000, 540);
        platform.Bounds = moved;
        var open = await engine.BeginOverviewAsync(TestContext.Current.CancellationToken);
        Assert.True(open.Applied);
        controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(moved, platform.Bounds);
        Assert.Equal(crossMonitor ? "monitor-B" : "monitor-A", Assert.Single(controller.Snapshot.Session.Windows).PinState!.MonitorId);
    }

    [Fact]
    public async Task ExternalGeometryBeforeOpeningIsReflectedInDraft()
    {
        await using var f = await Fixture.Create();
        f.Platform.Nodes[1].Bounds = new(600, 300, 1000, 600);
        await f.Open();
        Assert.Equal(new VirtualPoint(600, 300), f.Controller.Snapshot.Draft!.Layout.Windows[0].Bounds.Position);
        Assert.Empty(f.Platform.Moves);
    }

    [Fact]
    public async Task CancellationDuringFreshObserveWinsBeforeNativeAdmission()
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000));
        f.Platform.AfterObserve = () => { f.Platform.AfterObserve = null; f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)); };
        Assert.Contains(await f.Apply(open), r => r.Outcome == MotionOutcome.Cancelled);
        await f.Drain(); Assert.Empty(f.Platform.Moves);
        Assert.Equal(1000, f.Platform.Nodes[1].Bounds.Left);
    }

    [Fact]
    public async Task CancellationAfterAdmittedMoveReconcilesActualRatherThanAcknowledgingStaleSource()
    {
        await using var f = await Fixture.Create(); var open = await f.Open();
        f.Edit(open, f.Id, new(1500, 800, 1800, 1000));
        f.Platform.AfterMove = () => { f.Platform.AfterMove = null; f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)); };
        Assert.Contains(await f.Apply(open), r => r.Outcome == MotionOutcome.Cancelled);
        await f.Drain();
        Assert.Equal(1500, f.Platform.Nodes[1].Bounds.Left);
        Assert.Equal(1500, f.Controller.Snapshot.Session.Windows[0].Bounds.Position.X);
        Assert.Single(f.Platform.Moves);
    }

    [Fact]
    public async Task ReentrantEscapeOnEntryDoesNotReturnAnAlreadyDiscardedDraft()
    {
        await using var f = await Fixture.Create();
        f.Store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Overview) f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        };
        var result = await f.Engine.BeginOverviewAsync(TestContext.Current.CancellationToken);
        Assert.False(result.Applied);
        Assert.Null(result.DraftId);
        Assert.Null(f.Controller.Snapshot.Draft);
    }

    [Fact]
    public async Task LaterEscapeSupersedesOverviewEntryWaitingForNativeGate()
    {
        await using var f = await Fixture.Create(); f.Platform.BlockMove = true;
        ManagementTests.Pan(f.Controller, 25);
        await f.Platform.MoveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        try
        {
            var entering = f.Engine.BeginOverviewAsync(TestContext.Current.CancellationToken);
            f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
            f.Platform.MoveRelease.TrySetResult();
            Assert.False((await entering).Applied); await f.Drain();
            Assert.Null(f.Controller.Snapshot.Draft);
        }
        finally { f.Platform.MoveRelease.TrySetResult(); }
    }

    [Fact]
    public async Task NewOverviewWinsOverOldAdmittedApplyCompletion()
    {
        await using var f = await Fixture.Create(); var old = await f.Open();
        f.Edit(old, f.Id, new(1500, 800, 1800, 1000)); f.Platform.BlockMove = true;
        var applying = Task.Run(() => f.Apply(old));
        await f.Platform.MoveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        try
        {
            var entering = f.Engine.BeginOverviewAsync(TestContext.Current.CancellationToken);
            f.Platform.MoveRelease.TrySetResult();
            Assert.Contains(await applying, r => r.Outcome == MotionOutcome.Cancelled);
            var current = await entering;
            Assert.True(current.Applied); Assert.NotEqual(old.DraftId, current.DraftId);
            Assert.Equal(current.DraftId, f.Controller.Snapshot.Draft!.Id);
            Assert.Equal(1500, f.Controller.Snapshot.Draft.Layout.Windows[0].Bounds.Position.X);
        }
        finally { f.Platform.MoveRelease.TrySetResult(); }
    }

    [Fact]
    public async Task EditingFreedMonitorWindowRetainsOriginalReturnPositionAndSize()
    {
        var store = ManagementTests.Store(); using var controller = new ComposerController(store);
        var platform = new ManagementTests.Platform([]) { Topology = LifecycleManagementTests.Topology(true), Bounds = new(2200, 140, 2800, 540) };
        var journal = new ManagementTests.Journal([]);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        var id = Assert.Single(engine.Snapshot.ManagedWindowIds);
        await engine.SetPinnedAsync(id, true, TestContext.Current.CancellationToken);
        platform.Topology = LifecycleManagementTests.Topology(false);
        engine.NotifyLifecycleChanged(); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Single(engine.Snapshot.SuspendedPins);
        var open = await engine.BeginOverviewAsync(TestContext.Current.CancellationToken);
        Assert.True(open.Applied);
        controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, id, new(new(300, 300), new(400, 250))));
        Assert.Equal(MotionOutcome.Applied, Assert.Single(await engine.ApplyOverviewAsync(open.DraftId.Value, TestContext.Current.CancellationToken)).Outcome);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Single(engine.Snapshot.SuspendedPins);
        platform.Topology = LifecycleManagementTests.Topology(true, -1920);
        engine.NotifyLifecycleChanged(); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(-1640, 140, -1040, 540), platform.Bounds);
        Assert.Equal("monitor-B", Assert.Single(controller.Snapshot.Session.Windows).PinState!.MonitorId);
    }

    [Fact]
    public async Task RecoveryBlocksApplyAndStaleDraftDoesNotFinishNewOverview()
    {
        await using var f = await Fixture.Create(); var old = await f.Open();
        f.Controller.Dispatch(new CancelInput(InputCancelReason.User)); var current = await f.Open();
        Assert.Contains(await f.Apply(old), r => r.Outcome == MotionOutcome.Blocked);
        Assert.Equal(current.DraftId, f.Controller.Snapshot.Draft!.Id);
        f.Engine.RequestRecovery();
        Assert.Contains(await f.Apply(current), r => r.Outcome == MotionOutcome.Blocked);
        Assert.Empty(f.Platform.Moves);
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public ComposerStateStore Store { get; } = ManagementTests.Store();
        public ComposerController Controller { get; }
        public MultiPlatform Platform { get; } = new();
        public ManagementTests.Journal Journal { get; } = new([]);
        public WindowManagementEngine Engine { get; }
        public Guid Id { get; private set; }
        public Guid SecondId { get; private set; }
        private Fixture() { Controller = new(Store); Engine = new(Controller, Store, Platform, Journal); }
        public static async Task<Fixture> Create()
        {
            var f = new Fixture(); await f.Engine.InitializeAsync(TestContext.Current.CancellationToken);
            await f.Engine.ManageAsync([new(1, 10, "fixture.exe", "fixture"), new(2, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
            await f.Drain(); f.Id = f.Controller.Snapshot.Session.Windows[0].Id; f.SecondId = f.Controller.Snapshot.Session.Windows[1].Id;
            f.Platform.Moves.Clear(); return f;
        }
        public async Task<OverviewOpenResult> Open() { var result = await Engine.BeginOverviewAsync(TestContext.Current.CancellationToken); Assert.True(result.Applied, result.Message); return result; }
        public Task<IReadOnlyList<MotionResult>> Apply(OverviewOpenResult open) => Engine.ApplyOverviewAsync(open.DraftId!.Value, TestContext.Current.CancellationToken);
        public void Edit(OverviewOpenResult open, Guid id, PixelRect rect) => Assert.True(Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, id, new(new(rect.Left, rect.Top), new(rect.Width, rect.Height)))).Applied);
        public Task Drain() => Engine.DrainAsync(TestContext.Current.CancellationToken);
        public async ValueTask DisposeAsync() { Platform.MoveRelease.TrySetResult(); await Engine.DisposeAsync(); Controller.Dispose(); }
    }

    internal sealed class Node(long handle, PixelRect bounds)
    {
        public NativeWindowIdentity Identity { get; } = new(Guid.NewGuid(), handle, 10, 1000, 1, "fixture.exe", "fixture");
        public PixelRect Bounds = bounds;
        public SavedWindowState State = SavedWindowState.Normal;
    }
    internal sealed class MultiPlatform : IWindowMotionPlatform
    {
        public Dictionary<long, Node> Nodes { get; } = new() { [1] = new(1, new(1000, 500, 1300, 700)), [2] = new(2, new(100, 100, 400, 300)) };
        public List<NativeMove> Moves { get; } = [];
        public long FailHandle, AdjustHandle;
        public bool BlockMove;
        public TaskCompletionSource MoveEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource MoveRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action? AfterObserve, AfterMove;
        public CaptureResult Capture(WindowSelection selection) => Observe(Nodes[selection.HandleValue].Identity);
        public CaptureResult Observe(NativeWindowIdentity identity)
        {
            var result = !Nodes.TryGetValue(identity.HandleValue, out var node) ? new(null, MotionOutcome.NotFound) : node.Identity != identity ? new CaptureResult(null, MotionOutcome.IdentityMismatch)
                : new(new(node.Identity, node.Bounds, new(0, node.State == SavedWindowState.Normal ? 1u : node.State == SavedWindowState.Minimized ? 2u : 3u, 0, 0, 0, 0, node.Bounds), node.State), MotionOutcome.Applied);
            AfterObserve?.Invoke(); return result;
        }
        public DesktopTopology ReadTopology() => new([new("primary", new(new(0, 0), new(1920, 1080)), new(new(0, 0), new(1920, 1040)), true)]);
        public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken)
        {
            var results = new List<MotionResult>();
            foreach (var move in moves)
            {
                var node = Nodes[move.Identity.HandleValue];
                if (cancellationToken.IsCancellationRequested) { results.Add(new(move.WindowId, MotionOutcome.Cancelled)); continue; }
                if (move.ExpectedBounds is { } expected && node.Bounds != expected) { results.Add(new(move.WindowId, MotionOutcome.Conflict)); continue; }
                if (move.Identity.HandleValue == FailHandle) { results.Add(new(move.WindowId, MotionOutcome.NativeFailure)); continue; }
                Moves.Add(move); node.Bounds = move.Target;
                if (move.Identity.HandleValue == AdjustHandle) node.Bounds = node.Bounds with { Right = node.Bounds.Right + 10 };
                results.Add(new(move.WindowId, move.Identity.HandleValue == AdjustHandle ? MotionOutcome.VerificationFailed : MotionOutcome.Applied, ObservedBounds: node.Bounds));
            }
            if (BlockMove) { MoveEntered.TrySetResult(); MoveRelease.Task.GetAwaiter().GetResult(); }
            AfterMove?.Invoke(); return results;
        }
        public MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup)
        {
            if (!Nodes.TryGetValue(entry.Identity.HandleValue, out var node)) return new(entry.WindowId, MotionOutcome.NotFound);
            node.Bounds = entry.OriginalScreenBounds; node.State = entry.OriginalState; return new(entry.WindowId, MotionOutcome.Applied, ObservedBounds: node.Bounds);
        }
        public void ReleaseIdentity(NativeWindowIdentity identity) { }
    }
}
