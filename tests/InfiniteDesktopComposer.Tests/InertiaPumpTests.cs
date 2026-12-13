using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class InertiaPumpTests
{
    [Fact]
    public async Task PumpAdvancesTimedReleaseWithoutWpfAndDisposesTicker()
    {
        var store = InertiaControllerTests.Store(); using var controller = new ComposerController(store);
        await using var pump = new ComposerCommandPump(controller);
        var start = Environment.TickCount64 - 60d; var id = Guid.NewGuid();
        pump.TryPost(new BeginPan(id, new(0, 0), start));
        pump.TryPost(new MovePan(id, new(20, 0), start + 20));
        pump.TryPost(new MovePan(id, new(40, 0), start + 40));
        pump.TryPost(new EndPan(id, new(60, 0), start + 60));
        await Until(() => controller.Snapshot.Session.Camera.Fallback.Position.X < -65);
        pump.RequestCancel(InputCancelReason.Escape);
        await Until(() => controller.Snapshot.Mode == ComposerMode.Normal);
        await pump.DisposeAsync(); var before = controller.Snapshot;
        await Task.Delay(40, TestContext.Current.CancellationToken);
        Assert.Same(before, controller.Snapshot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThousandsOfTicksUseOneSlotAndCannotBlockInputOrOutrunRecovery(bool recovery)
    {
        var store = InertiaControllerTests.Store(); using var controller = new ComposerController(store);
        var entered = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Inertia && !entered.Task.IsCompleted)
            {
                entered.TrySetResult(state.OperationId!.Value);
                Assert.True(release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            }
        };
        await using var pump = CreateManualPump(controller, 1);
        var start = Guid.NewGuid();
        pump.TryPost(new BeginPan(start, new(0, 0), 1000));
        await Until(() => controller.Snapshot.Mode == ComposerMode.Panning);
        pump.TryPost(new EndPan(start, new(60, 0), 1060));
        try
        {
            var inertiaId = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            for (var index = 0; index < 10000; index++) Assert.True(pump.TryPost(new TickInertia(inertiaId, 1061 + index * .01)));
            if (recovery) pump.RequestRecovery();
            else Assert.True(pump.TryPost(new BeginPan(Guid.NewGuid(), new(5, 5), 1200)));
            release.Set();
            await Until(() => controller.Snapshot.Mode == (recovery ? ComposerMode.Recovery : ComposerMode.Panning));
            Assert.Equal(new VirtualPoint(-60, 0), controller.Snapshot.Session.Camera.Fallback.Position);
        }
        finally { release.Set(); }
    }

    private static ComposerCommandPump CreateManualPump(ComposerController controller, int capacity)
    {
        return new(controller, capacity, false);
    }

    internal static async Task Until(Func<bool> condition)
    {
        var stop = Environment.TickCount64 + 5000;
        while (!condition() && Environment.TickCount64 < stop) await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.True(condition(), "Timed controller condition was not observed.");
    }
}
