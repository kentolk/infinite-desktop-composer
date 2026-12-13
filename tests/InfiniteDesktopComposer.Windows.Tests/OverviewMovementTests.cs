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
public sealed class OverviewMovementTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NativeAdmissionRefusesGeometryChangedAfterPreparationAndStillMovesSibling()
    {
        await using var server = await MovementTests.Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var windows = server.Selections.Select(selection => platform.Capture(selection).Window!).ToArray();
        var targets = windows.Select(window => Shift(window.ScreenBounds, 200, 20)).ToArray();
        var external = Shift(windows[0].ScreenBounds, 50, 70);
        try
        {
            var moves = windows.Select((window, index) => new NativeMove(Guid.NewGuid(), window.Identity, targets[index], window.ScreenBounds)).ToArray();
            var result = platform.MoveBatch(moves, Token, () => SetBounds(windows[0].Identity, external));
            Assert.Equal(MotionOutcome.Conflict, result[0].Outcome);
            Assert.Equal(external, result[0].ObservedBounds);
            Assert.Equal(external, platform.Observe(windows[0].Identity).Window!.ScreenBounds);
            Assert.Equal(MotionOutcome.Applied, result[1].Outcome);
            Assert.Equal(targets[1], platform.Observe(windows[1].Identity).Window!.ScreenBounds);
        }
        finally
        {
            foreach (var window in windows)
            {
                platform.Restore(new(Guid.NewGuid(), window.Identity, window.ScreenBounds, window.Placement, window.State), platform.ReadTopology(), false);
                platform.ReleaseIdentity(window.Identity);
            }
        }
    }

    [Fact]
    public async Task RequiredDraftMoveThenEscapeLeavesOwnedWindowAt1000By500AndJournalUnchanged()
    {
        await using var fixture = await Fixture.Create();
        var original = fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == fixture.Free.WindowId);
        Assert.Equal(new VirtualPoint(1000, 500), original.Bounds.Position);
        var open = await fixture.Engine.BeginOverviewAsync(Token);
        Assert.True(open.Applied, open.Message);
        Assert.True(fixture.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, original.Id,
            new(new(1500, 800), original.Bounds.Size))).Applied);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(fixture.Free.OriginalScreenBounds, fixture.Actual(fixture.Free));
        Assert.Equal(original, fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == original.Id));
        Assert.True(fixture.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)).Applied);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(ComposerMode.Normal, fixture.Controller.Snapshot.Mode);
        Assert.Null(fixture.Controller.Snapshot.Draft);
        Assert.Equal(fixture.Free.OriginalScreenBounds, fixture.Actual(fixture.Free));
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        await fixture.AssertJournalUnchanged();
        await fixture.RecoverOriginals();
    }

    [Fact]
    public async Task ApplyMovesAndResizesOnlyFreeOwnedWindowWithoutActivationOrChangingRecoveryOriginals()
    {
        await using var fixture = await Fixture.Create();
        var pinnedModel = fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == fixture.Pinned.WindowId);
        var foreground = GetForegroundWindow();
        var relativeOrder = FirstPrecedesSecond(fixture.Free.Identity, fixture.Pinned.Identity);
        var open = await fixture.Engine.BeginOverviewAsync(Token);
        Assert.True(open.Applied, open.Message);
        var desired = new VirtualRect(new(500, 300), new(700, 400));
        Assert.True(fixture.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, fixture.Free.WindowId, desired)).Applied);
        Assert.False(fixture.Controller.Dispatch(new EditOverviewBounds(open.DraftId.Value, fixture.Pinned.WindowId, desired)).Applied);
        Assert.Equal(fixture.Free.OriginalScreenBounds, fixture.Actual(fixture.Free));
        var results = await fixture.Engine.ApplyOverviewAsync(open.DraftId.Value, Token);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(results, result => result.WindowId == fixture.Free.WindowId).Outcome);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(new PixelRect(500, 300, 1200, 700), fixture.Actual(fixture.Free));
        Assert.Equal(desired, fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == fixture.Free.WindowId).Bounds);
        Assert.Equal(pinnedModel, fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == fixture.Pinned.WindowId));
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        Assert.Equal(foreground, GetForegroundWindow());
        Assert.Equal(relativeOrder, FirstPrecedesSecond(fixture.Free.Identity, fixture.Pinned.Identity));
        Assert.Equal(ComposerMode.Normal, fixture.Controller.Snapshot.Mode);
        await fixture.AssertJournalUnchanged();
        await fixture.RecoverOriginals();
    }

    [Fact]
    public async Task ApplyRefusesExternalGeometryAndDoesNotReverseJumpAfterReturningToNormal()
    {
        await using var fixture = await Fixture.Create();
        var open = await fixture.Engine.BeginOverviewAsync(Token);
        Assert.True(open.Applied, open.Message);
        Assert.True(fixture.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, fixture.Free.WindowId,
            new(new(500, 300), new(700, 400)))).Applied);
        var external = new PixelRect(760, 420, 1380, 790);
        SetBounds(fixture.Free.Identity, external);
        var results = await fixture.Engine.ApplyOverviewAsync(open.DraftId.Value, Token);
        Assert.Equal(MotionOutcome.Conflict, Assert.Single(results, result => result.WindowId == fixture.Free.WindowId).Outcome);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(external, fixture.Actual(fixture.Free));
        Assert.Equal(fixture.Pinned.OriginalScreenBounds, fixture.Actual(fixture.Pinned));
        await fixture.AssertJournalUnchanged();
        await fixture.RecoverOriginals();
    }

    [Fact]
    public async Task ClosedSourceIsReportedWithoutApplyingItsOldDraftToAnotherWindow()
    {
        await using var fixture = await Fixture.Create();
        var open = await fixture.Engine.BeginOverviewAsync(Token);
        Assert.True(open.Applied, open.Message);
        Assert.True(fixture.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, fixture.Free.WindowId,
            new(new(500, 300), new(700, 400)))).Applied);
        Assert.True(PostMessageW((nint)fixture.Free.Identity.HandleValue, 0x10, 0, 0));
        await fixture.Server.Process.WaitForExitAsync(Token);
        var results = await fixture.Engine.ApplyOverviewAsync(open.DraftId.Value, Token);
        var result = Assert.Single(results, item => item.WindowId == fixture.Free.WindowId);
        Assert.Contains(result.Outcome, new[] { MotionOutcome.NotFound, MotionOutcome.IdentityMismatch });
        Assert.Equal(ComposerMode.Normal, fixture.Controller.Snapshot.Mode);
        await fixture.AssertJournalUnchanged();
    }

    [Fact]
    public async Task ApplyingParkedCardUsesDesiredWorldGeometryAndKeepsRecoveryBeforeImage()
    {
        await using var fixture = await Fixture.Create();
        var live = fixture.Controller.Snapshot;
        var free = live.Session.Windows.Single(window => window.Id == fixture.Free.WindowId);
        var far = free.Move(new(new(100000, 20000), free.Bounds.Size));
        Assert.True(fixture.Controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id,
            live.Session.Windows.Select(window => window.Id == far.Id ? far : window).ToArray())).Applied);
        await fixture.Engine.DrainAsync(Token);
        var parked = fixture.Actual(fixture.Free);
        Assert.NotEqual(fixture.Free.OriginalScreenBounds, parked);
        var open = await fixture.Engine.BeginOverviewAsync(Token);
        Assert.True(open.Applied, open.Message);
        Assert.Equal(far.Bounds, fixture.Controller.Snapshot.Draft!.Layout.Windows.Single(window => window.Id == far.Id).Bounds);
        var desired = new VirtualRect(new(600, 300), new(640, 360));
        Assert.True(fixture.Controller.Dispatch(new EditOverviewBounds(open.DraftId!.Value, far.Id, desired)).Applied);
        var results = await fixture.Engine.ApplyOverviewAsync(open.DraftId.Value, Token);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(results, result => result.WindowId == far.Id).Outcome);
        await fixture.Engine.DrainAsync(Token);
        Assert.Equal(new PixelRect(600, 300, 1240, 660), fixture.Actual(fixture.Free));
        Assert.Equal(desired, fixture.Controller.Snapshot.Session.Windows.Single(window => window.Id == far.Id).Bounds);
        await fixture.AssertJournalUnchanged();
        await fixture.RecoverOriginals();
    }

    private static PixelRect Shift(PixelRect bounds, int x, int y) => new(bounds.Left + x, bounds.Top + y, bounds.Right + x, bounds.Bottom + y);
    private static void SetBounds(NativeWindowIdentity identity, PixelRect bounds) => Assert.True(MovementNativeMethods.SetWindowPos(
        (nint)identity.HandleValue, 0, bounds.Left, bounds.Top, checked((int)bounds.Width), checked((int)bounds.Height), MovementNativeMethods.MoveFlags));
    private static bool FirstPrecedesSecond(NativeWindowIdentity first, NativeWindowIdentity second)
    {
        for (var candidate = GetWindow((nint)first.HandleValue, 2); candidate != 0; candidate = GetWindow(candidate, 2))
            if (candidate == (nint)second.HandleValue) return true;
        return false;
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
        internal required byte[] JournalBytes { get; init; }

        internal static async Task<Fixture> Create()
        {
            var server = await MovementTests.Server.Start();
            Assert.True(MovementNativeMethods.SetWindowPos((nint)server.Selections[0].HandleValue, 0, 1000, 500, 520, 320, MovementNativeMethods.MoveFlags));
            var store = new ComposerStateStore(new(new(Guid.NewGuid(), "Owned phase 8 Overview"), new CameraState(new(0, 0), 1), []));
            var controller = new ComposerController(store);
            var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
            var path = Path.Combine(server.Directory, "overview-recovery.json");
            var journal = new AtomicFileRecoveryJournal(path);
            var engine = new WindowManagementEngine(controller, store, platform, journal);
            try
            {
                await engine.InitializeAsync(Token);
                Assert.All(await engine.ManageAsync(server.Selections, Token), result => Assert.Equal(MotionOutcome.Applied, result.Outcome));
                await engine.DrainAsync(Token);
                var entries = (await journal.ReadAsync(Token)).Document!.PendingEntries;
                var free = entries.Single(entry => entry.Identity.HandleValue == server.Selections[0].HandleValue);
                var pinned = entries.Single(entry => entry.Identity.HandleValue == server.Selections[1].HandleValue);
                Assert.Equal(MotionOutcome.Applied, (await engine.SetPinnedAsync(pinned.WindowId, true, Token)).Outcome);
                await engine.DrainAsync(Token);
                return new() { Server = server, Controller = controller, Platform = platform, Journal = journal, Engine = engine,
                    Free = free, Pinned = pinned, JournalPath = path, JournalBytes = await File.ReadAllBytesAsync(path, Token) };
            }
            catch { await engine.DisposeAsync(); controller.Dispose(); await server.DisposeAsync(); throw; }
        }

        internal PixelRect Actual(RecoveryEntry entry) => Platform.Observe(entry.Identity).Window!.ScreenBounds;
        internal async Task AssertJournalUnchanged() => Assert.Equal(JournalBytes, await File.ReadAllBytesAsync(JournalPath, Token));
        internal async Task RecoverOriginals()
        {
            Assert.All(await Engine.RestoreAsync(false, Token), result => Assert.Equal(MotionOutcome.Applied, result.Outcome));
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessageW(nint handle, uint message, nint wParam, nint lParam);
}
