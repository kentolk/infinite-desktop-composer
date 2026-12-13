using System.Diagnostics;
using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class InertiaMovementTests(ITestOutputHelper output)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TimedReleaseMovesOwnedWindowThroughInertiaWhilePinnedSiblingAndRecoveryBeforeImagesStayFixed()
    {
        await using var fixture = await Fixture.Create();
        var original = fixture.Free.OriginalScreenBounds;
        var world = fixture.Controller.Snapshot.Session.Windows.ToDictionary(window => window.Id, window => window.Bounds);
        var foreground = GetForegroundWindow();
        var pinnedPrecedesFree = PinnedPrecedesFree(fixture);

        Fling(fixture.Controller, 1000);
        Assert.Equal(ComposerMode.Inertia, fixture.Controller.Snapshot.Mode);
        Assert.Equal(new VirtualPoint(-60, 0), fixture.Controller.Snapshot.Session.Camera.Fallback.Position);
        var operation = fixture.Controller.Snapshot.OperationId!.Value;
        var operationToken = fixture.Controller.OperationToken;
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(Shift(original, 60), fixture.Actual(fixture.Free));
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));

        Assert.True(fixture.Controller.Dispatch(new TickInertia(operation, 1076)).Applied);
        await fixture.Engine.DrainAsync(Token);
        // A 1 px/ms release decays over 16 ms to 15.376... additional pixels, rounded to 15.
        Assert.Equal(Shift(original, 75), fixture.Actual(fixture.Free));
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        Assert.Equal(ComposerMode.Inertia, fixture.Controller.Snapshot.Mode);
        Assert.True(fixture.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)).Applied);
        Assert.True(operationToken.IsCancellationRequested);
        var stoppedCamera = fixture.Controller.Snapshot.Session.Camera;
        var stoppedBounds = fixture.Actual(fixture.Free);
        Assert.False(fixture.Controller.Dispatch(new TickInertia(operation, 1092)).Applied);
        Assert.False(fixture.Controller.Dispatch(new EndInertia(operation)).Applied);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(stoppedCamera, fixture.Controller.Snapshot.Session.Camera);
        Assert.Equal(stoppedBounds, fixture.Actual(fixture.Free));
        Assert.Equal(foreground, GetForegroundWindow());
        Assert.Equal(pinnedPrecedesFree, PinnedPrecedesFree(fixture));
        foreach (var window in fixture.Controller.Snapshot.Session.Windows) Assert.Equal(world[window.Id], window.Bounds);
        await fixture.AssertJournalUnchanged();
        await fixture.AssertRecoveryRestoresOriginals();
    }

    [Fact]
    public async Task IndependentPumpTicksAdvanceActualOwnedHwndAfterReleaseAndCancellationStopsNativeDrift()
    {
        await using var fixture = await Fixture.Create();
        await using var pump = new ComposerCommandPump(fixture.Controller);
        var original = fixture.Free.OriginalScreenBounds;
        var world = fixture.Controller.Snapshot.Session.Windows.ToDictionary(window => window.Id, window => window.Bounds);
        var foreground = GetForegroundWindow();
        var pinnedPrecedesFree = PinnedPrecedesFree(fixture);
        var elapsed = Stopwatch.StartNew();
        // Capture-time history ends at the current monotonic clock. No test submits a TickInertia.
        Fling(fixture.Controller, Environment.TickCount64 - 60);
        await Until(() => fixture.Actual(fixture.Free).Left > original.Left + 65);
        var inertialBounds = fixture.Actual(fixture.Free);
        Assert.True(inertialBounds.Left > original.Left + 60, "The HWND must move beyond the released drag without another pointer event.");
        Assert.Equal(original.Width, inertialBounds.Width);
        Assert.Equal(original.Top, inertialBounds.Top);
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));

        pump.RequestCancel(InputCancelReason.Escape);
        await Until(() => fixture.Controller.Snapshot.Mode == ComposerMode.Normal);
        await fixture.Engine.DrainAsync(Token);
        var stopped = fixture.Actual(fixture.Free);
        var camera = fixture.Controller.Snapshot.Session.Camera;
        await Task.Delay(80, Token); // Several real timer opportunities must not revive a cancelled operation.
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(stopped, fixture.Actual(fixture.Free));
        Assert.Equal(camera, fixture.Controller.Snapshot.Session.Camera);
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        Assert.Equal(foreground, GetForegroundWindow());
        Assert.Equal(pinnedPrecedesFree, PinnedPrecedesFree(fixture));
        foreach (var window in fixture.Controller.Snapshot.Session.Windows) Assert.Equal(world[window.Id], window.Bounds);
        output.WriteLine($"Independent native inertia: observed displacement={inertialBounds.Left - original.Left}px; elapsed through cancellation={elapsed.ElapsedMilliseconds}ms; no manual ticks.");
        await fixture.AssertJournalUnchanged();
        await fixture.AssertRecoveryRestoresOriginals();
    }

    [Fact]
    public async Task NavigationBringsFarParkedOwnedWindowIntoWorkAreaWithoutLosingWorldPositionOrRevivingInertia()
    {
        await using var fixture = await Fixture.Create();
        var live = fixture.Controller.Snapshot;
        var target = live.Session.Windows.Single(window => window.Id == fixture.Free.WindowId);
        var far = target.Move(new(new(100000, 20000), target.Bounds.Size));
        Assert.True(fixture.Controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id,
            live.Session.Windows.Select(window => window.Id == far.Id ? far : window).ToArray())).Applied);
        await fixture.Engine.DrainAsync(Token);
        var topology = fixture.Platform.ReadTopology();
        var parked = fixture.Actual(fixture.Free);
        Assert.DoesNotContain(topology.Monitors, monitor => Intersects(parked, monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Right, monitor.Bounds.Bottom));
        Assert.InRange(parked.Left, -30000, 30000);
        Assert.InRange(parked.Right, -30000, 30000);
        Assert.InRange(parked.Top, -30000, 30000);
        Assert.InRange(parked.Bottom, -30000, 30000);

        Fling(fixture.Controller, 1000);
        var oldOperation = fixture.Controller.Snapshot.OperationId!.Value;
        var oldToken = fixture.Controller.OperationToken;
        Assert.True(fixture.Controller.Dispatch(new TickInertia(oldOperation, 1076)).Applied);
        await fixture.Engine.DrainAsync(Token);
        var foreground = GetForegroundWindow();
        var pinnedPrecedesFree = PinnedPrecedesFree(fixture);
        Assert.Equal(MotionOutcome.Applied, (await fixture.Engine.NavigateToAsync(fixture.Free.WindowId, Token)).Outcome);
        await fixture.Engine.DrainAsync(Token);

        Assert.Equal(ComposerMode.Normal, fixture.Controller.Snapshot.Mode);
        Assert.True(oldToken.IsCancellationRequested);
        Assert.Equal(far.Bounds, fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == far.Id).Bounds);
        var work = topology.Monitors.First(monitor => monitor.IsPrimary).WorkArea;
        var left = checked((int)Math.Round(work.Left + (work.Size.Width - far.Bounds.Size.Width) / 2, MidpointRounding.AwayFromZero));
        var top = checked((int)Math.Round(work.Top + (work.Size.Height - far.Bounds.Size.Height) / 2, MidpointRounding.AwayFromZero));
        var expected = new PixelRect(left, top, left + (int)far.Bounds.Size.Width, top + (int)far.Bounds.Size.Height);
        Assert.Equal(expected, fixture.Actual(fixture.Free));
        Assert.Equal(SavedWindowState.Normal, fixture.Platform.Observe(fixture.Free.Identity).Window!.State);
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        Assert.False(fixture.Controller.Dispatch(new TickInertia(oldOperation, 1092)).Applied);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(expected, fixture.Actual(fixture.Free));
        Assert.Equal(foreground, GetForegroundWindow());
        Assert.Equal(pinnedPrecedesFree, PinnedPrecedesFree(fixture));
        await fixture.AssertJournalUnchanged();
        await fixture.AssertRecoveryRestoresOriginals();
    }

    [Theory]
    [InlineData(6, SavedWindowState.Minimized)]
    [InlineData(3, SavedWindowState.Maximized)]
    public async Task NavigationRefusesNonNormalOwnedTargetWithoutForcingRestore(int nativeCommand, SavedWindowState state)
    {
        await using var fixture = await Fixture.Create();
        var camera = fixture.Controller.Snapshot.Session.Camera;
        var world = fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == fixture.Free.WindowId).Bounds;
        ShowWindow((nint)fixture.Free.Identity.HandleValue, nativeCommand);
        await Until(() => fixture.Platform.Observe(fixture.Free.Identity).Window?.State == state);

        Assert.Equal(MotionOutcome.NonNormal, (await fixture.Engine.NavigateToAsync(fixture.Free.WindowId, Token)).Outcome);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(state, fixture.Platform.Observe(fixture.Free.Identity).Window!.State);
        Assert.Equal(camera, fixture.Controller.Snapshot.Session.Camera);
        Assert.Equal(world, fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == fixture.Free.WindowId).Bounds);
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        await fixture.AssertJournalUnchanged();
        await fixture.AssertRecoveryRestoresOriginals();
    }

    private static void Fling(ComposerController controller, double startedAt)
    {
        var gesture = Guid.NewGuid();
        Assert.True(controller.Dispatch(new BeginPan(gesture, new(100, 100), startedAt)).Applied);
        Assert.True(controller.Dispatch(new MovePan(gesture, new(120, 100), startedAt + 20)).Applied);
        Assert.True(controller.Dispatch(new MovePan(gesture, new(140, 100), startedAt + 40)).Applied);
        Assert.True(controller.Dispatch(new EndPan(gesture, new(160, 100), startedAt + 60)).Applied);
    }

    private static PixelRect Shift(PixelRect bounds, int x) => new(bounds.Left + x, bounds.Top, bounds.Right + x, bounds.Bottom);
    private static bool Intersects(PixelRect bounds, double left, double top, double right, double bottom) =>
        bounds.Left < right && bounds.Right > left && bounds.Top < bottom && bounds.Bottom > top;

    private static bool PinnedPrecedesFree(Fixture fixture)
    {
        // Compare only the exact two fixture HWNDs: unrelated desktop windows may come and go.
        var seen = new HashSet<nint>();
        var pinned = (nint)fixture.Pinned.Identity.HandleValue;
        for (var previous = GetWindow((nint)fixture.Free.Identity.HandleValue, 3); previous != 0 && seen.Add(previous); previous = GetWindow(previous, 3))
            if (previous == pinned) return true;
        return false;
    }

    private static async Task Until(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10, Token);
        Assert.True(condition(), "Owned inertia fixture did not reach the expected native state.");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        internal required MovementTests.Server Server { get; init; }
        internal required ComposerController Controller { get; init; }
        internal required WindowsWindowMotionPlatform Platform { get; init; }
        internal required AtomicFileRecoveryJournal Journal { get; init; }
        internal required WindowManagementEngine Engine { get; init; }
        internal required RecoveryEntry Free { get; init; }
        internal required RecoveryEntry Pinned { get; init; }
        internal required string JournalPath { get; init; }
        internal required byte[] OriginalJournalBytes { get; init; }

        internal static async Task<Fixture> Create()
        {
            var server = await MovementTests.Server.Start();
            var store = new ComposerStateStore(new(new(Guid.NewGuid(), "Owned phase 7 inertia"), new CameraState(new(0, 0), 1), []));
            var controller = new ComposerController(store);
            var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
            var path = Path.Combine(server.Directory, "inertia-recovery.json");
            var journal = new AtomicFileRecoveryJournal(path);
            var engine = new WindowManagementEngine(controller, store, platform, journal);
            try
            {
                await engine.InitializeAsync(Token);
                Assert.All(await engine.ManageAsync(server.Selections, Token), result => Assert.Equal(MotionOutcome.Applied, result.Outcome));
                await engine.DrainAsync(Token);
                var entries = (await journal.ReadAsync(Token)).Document!.PendingEntries;
                Assert.Equal(2, entries.Count);
                Assert.All(entries, entry =>
                {
                    Assert.Equal(server.Process.Id, entry.Identity.ProcessId);
                    Assert.Equal(server.StartTime.ToFileTimeUtc(), entry.Identity.ProcessCreationFileTimeUtc);
                });
                var free = entries.Single(entry => entry.Identity.HandleValue == server.Selections[0].HandleValue);
                var pinned = entries.Single(entry => entry.Identity.HandleValue == server.Selections[1].HandleValue);
                Assert.Equal(MotionOutcome.Applied, (await engine.SetPinnedAsync(pinned.WindowId, true, Token)).Outcome);
                await engine.DrainAsync(Token);
                return new() { Server = server, Controller = controller, Platform = platform, Journal = journal, Engine = engine,
                    Free = free, Pinned = pinned, JournalPath = path, OriginalJournalBytes = await File.ReadAllBytesAsync(path, Token) };
            }
            catch
            {
                await engine.DisposeAsync();
                controller.Dispose();
                await server.DisposeAsync();
                throw;
            }
        }

        internal PixelRect Actual(RecoveryEntry entry) => Platform.Observe(entry.Identity).Window!.ScreenBounds;

        internal async Task AssertJournalUnchanged()
        {
            Assert.Equal(OriginalJournalBytes, await File.ReadAllBytesAsync(JournalPath, Token));
            var entries = (await Journal.ReadAsync(Token)).Document!.PendingEntries;
            Assert.Equal(2, entries.Count);
            Assert.Contains(Free, entries);
            Assert.Contains(Pinned, entries);
        }

        internal async Task AssertRecoveryRestoresOriginals()
        {
            var results = await Engine.RestoreAsync(false, Token);
            Assert.Equal(2, results.Count);
            Assert.All(results, result => Assert.Equal(MotionOutcome.Applied, result.Outcome));
            var catalog = new WindowsWindowCatalog();
            foreach (var entry in new[] { Free, Pinned })
                Assert.Equal(entry.OriginalScreenBounds, catalog.Inspect((nint)entry.Identity.HandleValue, new(Environment.ProcessId))!.Facts.Bounds);
            Assert.Empty((await Journal.ReadAsync(Token)).Document!.PendingEntries);
        }

        public async ValueTask DisposeAsync()
        {
            try { await Engine.DisposeAsync(); }
            finally { Controller.Dispose(); await Server.DisposeAsync(); }
        }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint handle, uint command);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint handle, int command);
}
