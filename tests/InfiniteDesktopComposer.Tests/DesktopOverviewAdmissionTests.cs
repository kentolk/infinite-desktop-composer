using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class DesktopOverviewAdmissionTests
{
    [Theory]
    [InlineData(120, 1)]
    [InlineData(-120, 1 / 1.44)]
    public async Task WheelSampledBeforeAdmissionCommitCanBeOfferedAfterTheCommit(int delta, double zoom)
    {
        using var f = new Fixture();
        var opening = f.Open();
        // The native producer can be descheduled between snapshotting the controller and enqueueing.
        var sampled = f.Controller.Snapshot;
        f.Release.SetResult();
        await opening;
        Assert.True(f.Queue.TryOffer(sampled.Session.Workspace.Id, sampled.InputRevision, new(0, 0), delta, out _));
        var pending = Assert.IsType<DesktopWheelRequest>(f.Queue.Take());
        Assert.Equal(f.Controller.Snapshot.InputRevision, pending.InputRevision);
        var shown = Assert.IsType<DesktopOverviewPresentation>(f.Shown);
        var navigation = new DesktopOverviewNavigation(shown.Bounds, shown.Camera);
        navigation.TryWheel(shown.Pointer, shown.Delta, false, out _);
        navigation.TryWheel(pending.Pointer, pending.Delta, false, out var accepted);
        Assert.Equal(zoom, navigation.View.Zoom, 10);
        Assert.Equal(delta > 0, accepted is not null);
    }

    [Fact]
    public async Task CompletedAdmissionBridgeEndsWithItsCanceledGeneration()
    {
        using var f = new Fixture();
        var opening = f.Open();
        var sampled = f.Controller.Snapshot;
        f.Release.SetResult(); await opening;
        f.Queue.Cancel();
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        f.Queue.TryOffer(sampled.Session.Workspace.Id, sampled.InputRevision, new(0, 0), -120, out _);
        Assert.NotEqual(f.Controller.Snapshot.InputRevision, f.Queue.Take()!.InputRevision);
    }

    [Theory]
    [InlineData(120, 1)]
    [InlineData(-120, 1 / 1.44)]
    public async Task WheelAcceptedDuringDeferredAdmissionSurvivesTheControllersOwnRevisionChanges(int pendingDelta, double zoom)
    {
        using var f = new Fixture();
        var originalRevision = f.Controller.Snapshot.InputRevision;
        var opening = f.Open();
        Assert.Equal(originalRevision + 1, f.Controller.Snapshot.InputRevision);
        Assert.False(opening.IsCompleted);
        Assert.True(f.Offer(pendingDelta));
        f.Release.SetResult();
        await opening;
        Assert.Equal(originalRevision + 2, f.Controller.Snapshot.InputRevision);
        var shown = Assert.IsType<DesktopOverviewPresentation>(f.Shown);
        var navigation = new DesktopOverviewNavigation(shown.Bounds, shown.Camera);
        navigation.TryWheel(shown.Pointer, shown.Delta, false, out _);
        var pending = Assert.IsType<DesktopWheelRequest>(f.Queue.Take());
        // This is the same strict revision boundary used by the real host drain.
        Assert.Equal(f.Controller.Snapshot.InputRevision, pending.InputRevision);
        Assert.True(f.Queue.IsCurrent(pending));
        navigation.TryWheel(pending.Pointer, pending.Delta, false, out var accepted);
        Assert.Equal(zoom, navigation.View.Zoom, 10);
        Assert.Equal(pendingDelta > 0, accepted is not null);
    }

    [Fact]
    public async Task WheelsOnBothSidesOfEnterOverviewCoalesceWithinTheSameAdmission()
    {
        using var f = new Fixture();
        f.AfterEnter = () => Assert.True(f.Offer(-120));
        var opening = f.Open();
        Assert.True(f.Offer(-120));
        f.Release.SetResult();
        await opening;
        Assert.NotNull(f.Shown);
        var pending = Assert.IsType<DesktopWheelRequest>(f.Queue.Take());
        Assert.Equal(-240, pending.Delta);
        Assert.Equal(f.Controller.Snapshot.InputRevision, pending.InputRevision);
    }

    [Theory]
    [InlineData("escape")]
    [InlineData("recovery")]
    [InlineData("workspace")]
    [InlineData("input")]
    [InlineData("newoperation")]
    [InlineData("disabled")]
    [InlineData("exit")]
    public async Task SupersededAdmissionNeverShowsOrRetainsAnOpeningBatch(string interruption)
    {
        using var f = new Fixture();
        var opening = f.Open();
        Assert.True(f.Offer(-120));
        switch (interruption)
        {
            case "escape": f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)); break;
            case "recovery": f.Controller.Dispatch(new RequestRecovery()); break;
            case "workspace": f.Controller.Dispatch(new SwitchWorkspace(ManagementTests.Store().Snapshot.Session)); break;
            case "input": f.Controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0))); break;
            case "newoperation": f.Controller.Dispatch(new CancelInput(InputCancelReason.NewOperation)); break;
            case "disabled": f.Controller.Dispatch(new CancelInput(InputCancelReason.InputDisabled)); break;
            case "exit": f.Active = false; f.Queue.Cancel(); break;
        }
        f.Release.SetResult();
        await opening;
        Assert.Null(f.Shown);
        Assert.Null(f.Queue.Take());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterEnterBeforeTheAwaitResumesCannotPublishTheWindow(bool cancelGeneration)
    {
        using var f = new Fixture();
        f.AfterEnter = () =>
        {
            if (cancelGeneration) f.Queue.Cancel();
            else f.Controller.Dispatch(new CancelInput(InputCancelReason.NewOperation));
        };
        var opening = f.Open();
        Assert.True(f.Offer(-120));
        f.Release.SetResult();
        await opening;
        Assert.Null(f.Shown);
        Assert.Null(f.Queue.Take());
        Assert.Null(f.Controller.Snapshot.Draft);
    }

    [Fact]
    public async Task SynchronousAdmissionAlsoRebasesOnlyItsOwnPendingWheel()
    {
        using var f = new Fixture();
        f.AfterEnter = () => Assert.True(f.Offer(-120));
        f.Release.SetResult();
        await f.Open();
        Assert.NotNull(f.Shown);
        Assert.Equal(f.Controller.Snapshot.InputRevision, f.Queue.Take()!.InputRevision);
    }

    [Fact]
    public async Task AbortedOldGenerationDoesNotDiscardFreshIntentFromANewerGeneration()
    {
        using var f = new Fixture();
        var opening = f.Open();
        f.Queue.Cancel();
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        Assert.True(f.Offer(-120));
        f.Release.SetResult();
        await opening;
        Assert.Null(f.Shown);
        var fresh = Assert.IsType<DesktopWheelRequest>(f.Queue.Take());
        Assert.True(f.Queue.IsCurrent(fresh));
        Assert.Equal(f.Controller.Snapshot.InputRevision, fresh.InputRevision);
    }

    [Fact]
    public async Task TopologyIsReadAfterAdmissionAndTheSameSnapshotDefinesSurfaceAndRenderer()
    {
        using var f = new Fixture();
        var opening = f.Open();
        var fresh = Topology("B", -2560, -1440, 3840, 2160);
        f.Topology = fresh;
        f.Release.SetResult();
        await opening;
        var shown = Assert.IsType<DesktopOverviewPresentation>(f.Shown);
        Assert.Same(fresh, shown.Topology);
        Assert.Equal(new PixelRect(-2560, -1440, 3840, 2160), shown.Bounds);
        Assert.Equal(1, f.TopologyReads);
    }

    [Fact]
    public async Task TopologyChangeFollowedByCancellationDoesNotReadOrShowStaleEntry()
    {
        using var f = new Fixture();
        var opening = f.Open();
        f.Topology = Topology("B", -2560, -1440, 3840, 2160);
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        f.Release.SetResult();
        await opening;
        Assert.Null(f.Shown);
        Assert.Equal(0, f.TopologyReads);
    }

    [Fact]
    public async Task CancellationWhileReadingFreshTopologyCannotShowTheAdmittedDraft()
    {
        using var f = new Fixture();
        f.OnTopologyRead = () => f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        var opening = f.Open();
        f.Release.SetResult();
        await opening;
        Assert.Null(f.Shown);
    }

    [Fact]
    public async Task EmptyFreshTopologyCancelsTheOwnedDraft()
    {
        using var f = new Fixture();
        var opening = f.Open();
        f.Topology = new([]);
        f.Release.SetResult();
        await opening;
        Assert.Null(f.Shown);
        Assert.Null(f.Controller.Snapshot.Draft);
        Assert.Equal(ComposerMode.Normal, f.Controller.Snapshot.Mode);
    }

    private static DesktopTopology Topology(string id, int left, int top, int right, int bottom) =>
        new([new(id, new(new(left, top), new(right - left, bottom - top)),
            new(new(left, top), new(right - left, bottom - top)), true)]);

    private sealed class Fixture : IDisposable
    {
        internal readonly ComposerController Controller = new(ManagementTests.Store());
        internal readonly DesktopWheelQueue Queue = new();
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal DesktopTopology Topology = DesktopOverviewAdmissionTests.Topology("A", 0, 0, 1920, 1080);
        internal DesktopOverviewPresentation? Shown;
        internal Action? OnTopologyRead, AfterEnter;
        internal int TopologyReads;
        internal bool Active = true;

        internal bool Offer(int delta)
        {
            var live = Controller.Snapshot;
            return Queue.TryOffer(live.Session.Workspace.Id, live.InputRevision, new(0, 0), delta, out _);
        }

        internal Task Open()
        {
            Offer(-120);
            var request = Queue.Take()!;
            return DesktopOverviewAdmission.OpenAsync(Controller, Queue, request, request.Pointer, request.Delta,
                Begin, () => { TopologyReads++; OnTopologyRead?.Invoke(); return Topology; }, () => Active, value => Shown = value);
        }

        // Mirrors engine admission using the real controller, deferring only its mutation wait.
        private async Task<OverviewOpenResult> Begin()
        {
            var cancelled = Controller.Dispatch(new CancelInput(InputCancelReason.NewOperation));
            var revision = cancelled.Snapshot.InputRevision;
            await Release.Task;
            var live = Controller.Snapshot;
            if (live.InputRevision != revision || live.Mode != ComposerMode.Normal)
                return new(false, null, [], "superseded");
            var entered = Controller.Dispatch(new EnterOverview(live.Version, revision));
            AfterEnter?.Invoke();
            return new(entered.Applied, entered.Snapshot.Draft?.Id, []);
        }

        public void Dispose() => Controller.Dispose();
    }
}
