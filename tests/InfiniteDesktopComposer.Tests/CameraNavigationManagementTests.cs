using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class CameraNavigationManagementTests
{
    [Fact]
    public async Task FarParkedWindowNavigatesUsingDesiredWorldAndDoesNotRewriteRecovery()
    {
        var log = new List<string>(); var store = InertiaControllerTests.Store(); using var controller = new ComposerController(store);
        var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var original = Assert.Single(journal.Document!.PendingEntries);
        ManagementTests.Pan(controller, 100000); await engine.DrainAsync(TestContext.Current.CancellationToken);
        var world = Assert.Single(controller.Snapshot.Session.Windows).Bounds;
        Assert.False(platform.Bounds.Intersects(new(0, 0, 1920, 1080)));
        var result = await Navigate(engine, original.WindowId);
        Assert.Equal(MotionOutcome.Applied, result.Outcome);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(world, Assert.Single(controller.Snapshot.Session.Windows).Bounds);
        Assert.Equal(new PixelRect(810, 420, 1110, 620), platform.Bounds);
        Assert.Equal(original, Assert.Single(journal.Document.PendingEntries));
    }

    [Fact]
    public async Task NavigationCancelsInertiaAndRejectsMissingNonNormalAndRecoveryTargets()
    {
        var log = new List<string>(); var store = InertiaControllerTests.Store(); using var controller = new ComposerController(store);
        var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var id = Assert.Single(engine.Snapshot.ManagedWindowIds);
        InertiaControllerTests.Fling(controller); var old = controller.Snapshot.OperationId!.Value;
        Assert.Equal(MotionOutcome.Applied, (await Navigate(engine, id)).Outcome);
        Assert.False(controller.Dispatch(new TickInertia(old, 1090)).Applied);
        Assert.Equal(MotionOutcome.NotFound, (await Navigate(engine, Guid.NewGuid())).Outcome);
        platform.State = SavedWindowState.Minimized;
        Assert.Equal(MotionOutcome.NonNormal, (await Navigate(engine, id)).Outcome);
        engine.RequestRecovery(); var before = controller.Snapshot.Session.Camera;
        Assert.Equal(MotionOutcome.Blocked, (await Navigate(engine, id)).Outcome); Assert.Equal(before, controller.Snapshot.Session.Camera);
    }

    [Fact]
    public async Task NavigationToPinnedTargetCancelsInertiaWithoutCameraOrWindowMovement()
    {
        var log = new List<string>(); var store = InertiaControllerTests.Store(); using var controller = new ComposerController(store);
        var platform = new ManagementTests.Platform(log); var journal = new ManagementTests.Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        var id = Assert.Single(engine.Snapshot.ManagedWindowIds); await engine.SetPinnedAsync(id, true, TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        InertiaControllerTests.Fling(controller); var camera = controller.Snapshot.Session.Camera; log.Clear();
        Assert.Equal(MotionOutcome.Applied, (await Navigate(engine, id)).Outcome); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(camera, controller.Snapshot.Session.Camera); Assert.DoesNotContain("move", log);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
    }

    private static async Task<MotionResult> Navigate(WindowManagementEngine engine, Guid id)
    {
        return await engine.NavigateToAsync(id, TestContext.Current.CancellationToken);
    }
}
