using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class NavigationCancellationTests
{
    [Fact]
    public async Task NavigationInvalidatesGesturesAlreadyQueuedBeforeItsRequest()
    {
        await using var f = await Fixture.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        f.Store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Inertia && !entered.Task.IsCompleted)
            { entered.TrySetResult(); Assert.True(release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)); }
        };
        await using var pump = new ComposerCommandPump(f.Controller, enableAutomaticInertia: false);
        try
        {
            pump.TryPost(new BeginInertia(Guid.NewGuid()));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var old = Guid.NewGuid();
            pump.TryPost(new BeginPan(old, new(0, 0), 1000));
            pump.TryPost(new MovePan(old, new(20, 0), 1020));
            pump.TryPost(new EndPan(old, new(60, 0), 1060));
            Assert.Equal(MotionOutcome.Applied, (await f.Engine.NavigateToAsync(f.Id, TestContext.Current.CancellationToken)).Outcome);
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
            var centered = f.Controller.Snapshot;
            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Store.Changed += (_, value) =>
            {
                if (value.Version == centered.Version + 1 && value.Mode == ComposerMode.Normal && value.OperationId is null
                    && value.Session.Camera == centered.Session.Camera) barrier.TrySetResult();
            };
            // This accepted no-op navigation can publish only if earlier stale input was rejected.
            pump.TryPost(new NavigateCamera(centered.Version, centered.Session.Workspace.Id, f.Id, centered.Session.Camera.Fallback));
            release.Set();
            await barrier.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.Equal(centered.Session.Camera, f.Controller.Snapshot.Session.Camera);
            Assert.Equal(ComposerMode.Normal, f.Controller.Snapshot.Mode);
        }
        finally { release.Set(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterCancellationOrCompletedGestureSupersedesNavigationWaitingForNativeGate(bool gesture)
    {
        await using var f = await Fixture.Create();
        f.Platform.BlockMove = true;
        ManagementTests.Pan(f.Controller, 25);
        await f.Platform.MoveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        try
        {
            var navigating = f.Engine.NavigateToAsync(f.Id, TestContext.Current.CancellationToken);
            if (gesture) ManagementTests.Pan(f.Controller, 10);
            else f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
            var newerCamera = f.Controller.Snapshot.Session.Camera;
            f.Platform.MoveRelease.TrySetResult();
            Assert.Equal(MotionOutcome.Cancelled, (await navigating).Outcome);
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken);
            Assert.Equal(newerCamera, f.Controller.Snapshot.Session.Camera);
        }
        finally { f.Platform.MoveRelease.TrySetResult(); }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public ComposerStateStore Store { get; } = InertiaControllerTests.Store();
        public ComposerController Controller { get; }
        public ManagementTests.Platform Platform { get; } = new([]);
        public WindowManagementEngine Engine { get; }
        public Guid Id => Assert.Single(Engine.Snapshot.ManagedWindowIds);
        private Fixture() { Controller = new(Store); Engine = new(Controller, Store, Platform, new ManagementTests.Journal([])); }
        public static async Task<Fixture> Create()
        {
            var f = new Fixture(); await f.Engine.InitializeAsync(TestContext.Current.CancellationToken);
            await f.Engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
            await f.Engine.DrainAsync(TestContext.Current.CancellationToken); return f;
        }
        public async ValueTask DisposeAsync() { Platform.MoveRelease.TrySetResult(); await Engine.DisposeAsync(); Controller.Dispose(); }
    }
}
