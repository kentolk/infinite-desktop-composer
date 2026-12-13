using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class CanvasNavigationTests
{
    [Fact]
    public void ControllerAcceptsCameraWithoutWindowTargetAndPreservesPlacements()
    {
        using var controller = new ComposerController(ManagementTests.Store());
        var before = controller.Snapshot;
        var target = new CameraState(new(-640, 125), 1);
        var accepted = controller.Dispatch(Command(before.Version, before.Session.Workspace.Id, target));
        Assert.True(accepted.Applied);
        Assert.Equal(target, controller.Snapshot.Session.Camera);
        Assert.Empty(controller.Snapshot.Session.Windows);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.Equal(before.InputRevision + 1, controller.Snapshot.InputRevision);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("workspace")]
    [InlineData("zoom")]
    [InlineData("null")]
    [InlineData("pan")]
    [InlineData("inertia")]
    [InlineData("overview")]
    [InlineData("recovery")]
    public void ControllerRejectsStaleOrNonNormalCanvasTargetWithoutChangingState(string invalid)
    {
        using var controller = new ComposerController(ManagementTests.Store());
        switch (invalid)
        {
            case "pan": controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0))); break;
            case "inertia": controller.Dispatch(new BeginInertia(Guid.NewGuid())); break;
            case "overview": controller.Dispatch(new EnterOverview()); break;
            case "recovery": controller.Dispatch(new RequestRecovery()); break;
        }
        var before = controller.Snapshot;
        CameraState? target = invalid == "null" ? null : new(new(70, -90), invalid == "zoom" ? .5 : 1);
        var rejected = controller.Dispatch(Command(invalid == "version" ? before.Version - 1 : before.Version,
            invalid == "workspace" ? Guid.NewGuid() : before.Session.Workspace.Id, target));
        Assert.False(rejected.Applied);
        Assert.Same(before, controller.Snapshot);
    }

    [Theory]
    [InlineData(false, SavedWindowState.Normal, 35, -25, 65, 125)]
    [InlineData(true, SavedWindowState.Normal, 35, -25, 100, 100)]
    [InlineData(false, SavedWindowState.Minimized, 35, -25, 100, 100)]
    [InlineData(false, SavedWindowState.Maximized, 35, -25, 100, 100)]
    public async Task CanvasCameraProjectsNormalWindowsPreservingSizesPinsAndRecovery(bool pinned, SavedWindowState state,
        double cameraX, double cameraY, int left, int top)
    {
        await using var f = await Fixture.Create(manage: true, state);
        if (pinned)
        {
            await f.Engine.SetPinnedAsync(f.Id, true, TestContext.Current.CancellationToken);
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
        }
        var before = Assert.Single(f.Controller.Snapshot.Session.Windows);
        var original = Assert.Single(f.Journal.Document!.PendingEntries);
        var recoveryCamera = f.Journal.Document.OriginalCamera;
        var target = new CameraState(new(cameraX, cameraY), 1);
        var result = await Navigate(f.Engine, f.WorkspaceId, target);
        Assert.Equal(MotionOutcome.Applied, result.Outcome);
        Assert.Equal(Guid.Empty, result.WindowId);
        await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(target, f.Controller.Snapshot.Session.Camera);
        Assert.Equal(new PixelRect(left, top, left + 300, top + 200), f.Platform.Bounds);
        var after = Assert.Single(f.Controller.Snapshot.Session.Windows);
        Assert.Equal(before, after);
        Assert.Equal(original, Assert.Single(f.Journal.Document.PendingEntries));
        Assert.Equal(recoveryCamera, f.Journal.Document.OriginalCamera);
        if (pinned || state != SavedWindowState.Normal) Assert.DoesNotContain("move", f.Log);
    }

    [Fact]
    public async Task EmptyWorkspaceAcceptsAnyNormalCameraEvenWithoutMonitors()
    {
        await using var f = await Fixture.Create();
        f.Platform.Topology = new([]);
        var target = new CameraState(new(-987654, 456789), 1);
        var result = await Navigate(f.Engine, f.WorkspaceId, target);
        Assert.Equal(MotionOutcome.Applied, result.Outcome);
        Assert.Equal(Guid.Empty, result.WindowId);
        Assert.Equal(target, f.Controller.Snapshot.Session.Camera);
        Assert.Empty(f.Controller.Snapshot.Session.Windows);
        Assert.Null(f.Journal.Document);
        Assert.Empty(f.Log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanvasNavigationCancelsExistingPanOrInertia(bool inertia)
    {
        await using var f = await Fixture.Create();
        if (inertia) InertiaControllerTests.Fling(f.Controller);
        else f.Controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0)));
        var old = f.Controller.Snapshot.OperationId!.Value;
        var token = f.Controller.OperationToken;
        var target = new CameraState(new(73, 19), 1);
        Assert.Equal(MotionOutcome.Applied, (await Navigate(f.Engine, f.WorkspaceId, target)).Outcome);
        Assert.True(token.IsCancellationRequested);
        Assert.False(f.Controller.Dispatch(new MovePan(old, new(500, 500))).Applied);
        Assert.False(f.Controller.Dispatch(new TickInertia(old, 1090)).Applied);
        Assert.Equal(target, f.Controller.Snapshot.Session.Camera);
        Assert.Equal(ComposerMode.Normal, f.Controller.Snapshot.Mode);
    }

    [Theory]
    [InlineData("workspace")]
    [InlineData("zoom")]
    [InlineData("null")]
    [InlineData("overview")]
    [InlineData("recovery")]
    [InlineData("uninitialized")]
    public async Task InvalidOrBlockedCanvasRequestDoesNotCancelCurrentOperation(string invalid)
    {
        await using var f = await Fixture.Create(initialize: invalid != "uninitialized");
        f.Controller.Dispatch(new BeginPan(Guid.NewGuid(), new(0, 0)));
        if (invalid == "overview") f.Controller.Dispatch(new EnterOverview());
        if (invalid == "recovery") f.Engine.RequestRecovery();
        var before = f.Controller.Snapshot;
        CameraState? target = invalid == "null" ? null : new(new(50, -75), invalid == "zoom" ? .8 : 1);
        var result = await Navigate(f.Engine, invalid == "workspace" ? Guid.NewGuid() : f.WorkspaceId, target);
        Assert.NotEqual(MotionOutcome.Applied, result.Outcome);
        Assert.Equal(Guid.Empty, result.WindowId);
        Assert.Same(before, f.Controller.Snapshot);
        Assert.Empty(f.Log);
    }

    [Theory]
    [InlineData("gesture")]
    [InlineData("cancel")]
    [InlineData("workspace")]
    [InlineData("recovery")]
    public async Task NewerInputAtCancellationPublicationCannotBeOverwrittenByCanvasRequest(string newer)
    {
        await using var f = await Fixture.Create();
        var workspace = f.WorkspaceId;
        f.Store.Changed += (_, snapshot) =>
        {
            if (snapshot.LastCancellation != InputCancelReason.NewOperation || snapshot.Version != 1) return;
            if (newer == "gesture") ManagementTests.Pan(f.Controller, 10);
            else if (newer == "cancel") f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
            else if (newer == "workspace") f.Controller.Dispatch(new SwitchWorkspace(new(new(Guid.NewGuid(), "new"), new CameraState(new(200, 300), 1), [])));
            else f.Engine.RequestRecovery();
        };
        var result = await Navigate(f.Engine, workspace, new CameraState(new(500, -400), 1));
        Assert.Equal(newer == "recovery" ? MotionOutcome.Blocked : MotionOutcome.Cancelled, result.Outcome);
        Assert.NotEqual(new CameraState(new(500, -400), 1), f.Controller.Snapshot.Session.Camera);
        Assert.Equal(newer == "gesture" ? 10 : newer == "workspace" ? 200 : 0, f.Controller.Snapshot.Session.Camera.Fallback.Position.X);
    }

    [Theory]
    [InlineData("gesture")]
    [InlineData("workspace")]
    [InlineData("recovery")]
    public async Task NewerInputWhileCanvasRequestWaitsForMutationGateWins(string newer)
    {
        await using var f = await Fixture.Create(manage: true);
        var workspace = f.WorkspaceId;
        f.Platform.BlockMove = true;
        ManagementTests.Pan(f.Controller, 25);
        await f.Platform.MoveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        try
        {
            var navigation = Navigate(f.Engine, workspace, new CameraState(new(500, -400), 1));
            if (newer == "gesture") ManagementTests.Pan(f.Controller, 10);
            else if (newer == "workspace") f.Controller.Dispatch(new SwitchWorkspace(new(new(Guid.NewGuid(), "new"), new CameraState(new(200, 300), 1), [])));
            else f.Engine.RequestRecovery();
            var before = f.Controller.Snapshot.Session.Camera;
            f.Platform.MoveRelease.TrySetResult();
            Assert.Equal(newer == "recovery" ? MotionOutcome.Blocked : MotionOutcome.Cancelled, (await navigation).Outcome);
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
            Assert.Equal(before, f.Controller.Snapshot.Session.Camera);
        }
        finally { f.Platform.MoveRelease.TrySetResult(); }
    }

    [Fact]
    public async Task CanvasRequestInvalidatesGesturesQueuedBeforeItsInputBoundary()
        => await VerifyQueuedGestureBoundary(directController: false);

    [Fact]
    public async Task DirectCanvasCommandInvalidatesPreviouslyQueuedGestures()
        => await VerifyQueuedGestureBoundary(directController: true);

    private static async Task VerifyQueuedGestureBoundary(bool directController)
    {
        await using var f = await Fixture.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        f.Store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Inertia && !entered.Task.IsCompleted)
            {
                entered.TrySetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            }
        };
        await using var pump = new ComposerCommandPump(f.Controller, enableAutomaticInertia: false);
        try
        {
            Assert.True(pump.TryPost(new BeginInertia(Guid.NewGuid())));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (directController) Assert.True(f.Controller.Dispatch(new CancelInput(InputCancelReason.User)).Applied);
            var old = Guid.NewGuid();
            Assert.True(pump.TryPost(new BeginPan(old, new(0, 0))));
            Assert.True(pump.TryPost(new EndPan(old, new(60, 0))));
            var target = new CameraState(new(-45, 70), 1);
            if (directController)
                Assert.True(f.Controller.Dispatch(Command(f.Controller.Snapshot.Version, f.WorkspaceId, target)).Applied);
            else Assert.Equal(MotionOutcome.Applied, (await Navigate(f.Engine, f.WorkspaceId, target)).Outcome);
            var accepted = f.Controller.Snapshot;
            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Store.Changed += (_, state) =>
            {
                if (state.Version == accepted.Version + 1 && state.Session.Camera == target && state.Mode == ComposerMode.Normal)
                    barrier.TrySetResult();
            };
            Assert.True(pump.TryPost(Command(accepted.Version, f.WorkspaceId, target)));
            release.Set();
            await barrier.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(target, f.Controller.Snapshot.Session.Camera);
            Assert.Equal(ComposerMode.Normal, f.Controller.Snapshot.Mode);
        }
        finally { release.Set(); }
    }

    private static ComposerCommand Command(long version, Guid workspace, CameraState? target)
        => new NavigateCanvasCamera(version, workspace, target!);

    private static Task<MotionResult> Navigate(WindowManagementEngine engine, Guid workspace, CameraState? target)
        => engine.NavigateCanvasAsync(workspace, target!, TestContext.Current.CancellationToken);

    private sealed class Fixture : IAsyncDisposable
    {
        public List<string> Log { get; } = [];
        public ComposerStateStore Store { get; } = ManagementTests.Store();
        public ComposerController Controller { get; }
        public ManagementTests.Platform Platform { get; }
        public ManagementTests.Journal Journal { get; }
        public WindowManagementEngine Engine { get; }
        public Guid WorkspaceId => Controller.Snapshot.Session.Workspace.Id;
        public Guid Id => Assert.Single(Engine.Snapshot.ManagedWindowIds);
        private Fixture()
        {
            Controller = new(Store); Platform = new(Log); Journal = new(Log);
            Engine = new(Controller, Store, Platform, Journal);
        }
        public static async Task<Fixture> Create(bool manage = false, SavedWindowState state = SavedWindowState.Normal, bool initialize = true)
        {
            var f = new Fixture(); f.Platform.State = state;
            if (initialize) await f.Engine.InitializeAsync(TestContext.Current.CancellationToken);
            if (manage) await f.Engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
            f.Log.Clear(); return f;
        }
        public async ValueTask DisposeAsync()
        {
            Platform.MoveRelease.TrySetResult(); await Engine.DisposeAsync(); Controller.Dispose();
        }
    }
}
