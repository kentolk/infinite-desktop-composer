using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class SavedWindowStateTests(ITestOutputHelper output)
{
    private static WindowsWindowMotionPlatform Platform() => new(new(Environment.ProcessId));
    private static RecoveryEntry Entry(CapturedWindow window) => new(Guid.NewGuid(), window.Identity, window.ScreenBounds, window.Placement, window.State);

    [Theory]
    [InlineData(SavedWindowState.Maximized)]
    [InlineData(SavedWindowState.Minimized)]
    public async Task ExplicitSavedStateRoundtripUsesRequestedNormalGeometry(SavedWindowState state)
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var captured = Assert.IsType<CapturedWindow>(platform.Capture(fixture.Selections[0]).Window);
        var entry = Entry(captured); var id = entry.WindowId;
        try
        {
            var target = new PixelRect(420, 240, 1040, 640);
            var result = platform.ApplySavedState(id, captured.Identity, target, state, TestContext.Current.CancellationToken);
            Assert.Equal(MotionOutcome.Applied, result.Outcome);
            var observed = Assert.IsType<CapturedWindow>(platform.Observe(captured.Identity).Window);
            Assert.Equal(state, observed.State);
            Assert.Equal(target, platform.ReadNormalBounds(captured.Identity));
            var restored = new PixelRect(500, 300, 1120, 700);
            result = platform.ApplySavedState(id, captured.Identity, restored, SavedWindowState.Normal, TestContext.Current.CancellationToken);
            Assert.Equal(MotionOutcome.Applied, result.Outcome);
            Assert.Equal(restored, platform.Observe(captured.Identity).Window!.ScreenBounds);
            Assert.Equal(SavedWindowState.Normal, platform.Observe(captured.Identity).Window!.State);
        }
        finally { platform.Restore(entry, platform.ReadTopology(), false); platform.ReleaseIdentity(captured.Identity); }
    }

    [Theory]
    [InlineData(SavedWindowState.Maximized)]
    [InlineData(SavedWindowState.Minimized)]
    public async Task InitiallyNonNormalEnrollmentRecordsNormalBoundsWithoutNormalizingNativeState(SavedWindowState state)
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var handle = (nint)fixture.Selections[0].HandleValue;
        var normal = new WindowsWindowCatalog().Inspect(handle, new(Environment.ProcessId))!.Facts.Bounds;
        ShowWindow(handle, state == SavedWindowState.Maximized ? 3 : 2);
        await MovementTests.Server.Until(() =>
        {
            var facts = new WindowsWindowCatalog().Inspect(handle, new(Environment.ProcessId))!.Facts;
            return state == SavedWindowState.Maximized ? facts.IsMaximized : facts.IsMinimized;
        });
        var store = new ComposerStateStore(new(new(Guid.NewGuid(), "Initial non-Normal geometry"), new CameraState(new(0, 0), 1), []));
        using var controller = new ComposerController(store);
        var journal = new AtomicFileRecoveryJournal(Path.Combine(fixture.Directory, "initial-state.json"));
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        var managed = Assert.Single(await engine.ManageAsync([fixture.Selections[0]], TestContext.Current.CancellationToken));
        Assert.Equal(MotionOutcome.NonNormal, managed.Outcome);
        var entry = Assert.Single((await journal.ReadAsync(TestContext.Current.CancellationToken)).Document!.PendingEntries);
        Assert.Equal(normal, platform.ReadNormalBounds(entry.Identity));
        var before = platform.Observe(entry.Identity).Window!;
        Assert.Equal(MotionOutcome.Applied, (await engine.NormalizeNewSavedBoundsAsync(managed.WindowId, TestContext.Current.CancellationToken)).Outcome);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var saved = Assert.Single(controller.Snapshot.Session.Windows);
        Assert.Equal(new VirtualRect(new(normal!.Value.Left, normal.Value.Top), new(normal.Value.Width, normal.Value.Height)), saved.Bounds);
        var after = platform.Observe(entry.Identity).Window!;
        Assert.Equal(state, saved.State); Assert.Equal(state, after.State); Assert.Equal(before.ScreenBounds, after.ScreenBounds);
        Assert.Equal(entry, Assert.Single((await journal.ReadAsync(TestContext.Current.CancellationToken)).Document!.PendingEntries));
    }

    [Fact]
    public async Task MaximizedSavedTargetUsesItsRequestedMonitorAndNormalBounds()
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var captured = Assert.IsType<CapturedWindow>(platform.Capture(fixture.Selections[0]).Window); var entry = Entry(captured);
        try
        {
            var topology = platform.ReadTopology(); var monitor = topology.Monitors.FirstOrDefault(m => !m.IsPrimary) ?? topology.Monitors.First();
            var left = (int)monitor.WorkArea.Left + 60; var top = (int)monitor.WorkArea.Top + 60;
            var target = new PixelRect(left, top, left + 620, top + 400);
            var result = platform.ApplySavedState(entry.WindowId, captured.Identity, target, SavedWindowState.Maximized, CancellationToken.None);
            Assert.Equal(MotionOutcome.Applied, result.Outcome);
            Assert.Equal(target, platform.ReadNormalBounds(captured.Identity));
            var actual = platform.Observe(captured.Identity).Window!;
            Assert.Equal(SavedWindowState.Maximized, actual.State);
            Assert.True(actual.ScreenBounds.Left < monitor.Bounds.Right && actual.ScreenBounds.Right > monitor.Bounds.Left);
            output.WriteLine($"Monitors={topology.Monitors.Count}; maximized target monitor={monitor.RuntimeId}; normal={target}; actual={actual.ScreenBounds}.");
        }
        finally { platform.Restore(entry, platform.ReadTopology(), false); platform.ReleaseIdentity(captured.Identity); }
    }

    [Theory]
    [InlineData(SavedWindowState.Normal)]
    [InlineData(SavedWindowState.Minimized)]
    [InlineData(SavedWindowState.Maximized)]
    public async Task SavedEnrollmentJournalsOriginalBeforeStateChangeAndRecoveryRestoresIt(SavedWindowState state)
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var original = new WindowsWindowCatalog().Inspect((nint)fixture.Selections[0].HandleValue, new(Environment.ProcessId))!.Facts.Bounds;
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), "Saved state native");
        var id = Guid.NewGuid(); var target = new PixelRect(420, 240, 1040, 640);
        var saved = new WindowPlacement(id, workspace.Id,
            new(Path.GetFileNameWithoutExtension(fixture.Selections[0].ExecutablePath), fixture.Selections[0].ExecutablePath, fixture.Selections[0].ClassName),
            new(new(target.Left, target.Top), new(target.Width, target.Height)), state);
        var store = new ComposerStateStore(new(workspace, new CameraState(new(0, 0), 1), [saved])); using var controller = new ComposerController(store);
        var journal = new AtomicFileRecoveryJournal(Path.Combine(fixture.Directory, "saved-state.json"));
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        var result = await engine.RestoreSavedWindowAsync(saved, fixture.Selections[0], controller.Snapshot.InputRevision, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(MotionOutcome.Applied, result.Outcome);
        var beforeImage = Assert.Single((await journal.ReadAsync(TestContext.Current.CancellationToken)).Document!.PendingEntries);
        Assert.Equal(id, beforeImage.WindowId); Assert.Equal(original, beforeImage.OriginalScreenBounds);
        Assert.Equal(SavedWindowState.Normal, beforeImage.OriginalState);
        Assert.Equal(id, Assert.Single(engine.Snapshot.ManagedWindowIds));
        Assert.Equal(state, platform.Observe(beforeImage.Identity).Window!.State);
        Assert.Equal(target, platform.ReadNormalBounds(beforeImage.Identity));
        Assert.Equal(MotionOutcome.Applied, Assert.Single(await engine.RestoreAsync(false, TestContext.Current.CancellationToken)).Outcome);
        Assert.Empty((await journal.ReadAsync(TestContext.Current.CancellationToken)).Document!.PendingEntries);
        Assert.Equal(original, new WindowsWindowCatalog().Inspect((nint)fixture.Selections[0].HandleValue, new(Environment.ProcessId))!.Facts.Bounds);
    }

    [Fact]
    public async Task WrongIdentityAndPreCancelledRequestNeverChangeTheOwnedWindow()
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var captured = Assert.IsType<CapturedWindow>(platform.Capture(fixture.Selections[0]).Window); var entry = Entry(captured);
        try
        {
            var original = captured.Identity;
            var wrong = new NativeWindowIdentity(Guid.NewGuid(), original.HandleValue, original.ProcessId, original.ProcessCreationFileTimeUtc,
                original.ThreadId, original.ExecutablePath, original.ClassName);
            Assert.Equal(MotionOutcome.IdentityMismatch, platform.ApplySavedState(entry.WindowId, wrong, new(420, 240, 1040, 640), SavedWindowState.Maximized, CancellationToken.None).Outcome);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Equal(MotionOutcome.Cancelled, platform.ApplySavedState(entry.WindowId, original, new(420, 240, 1040, 640), SavedWindowState.Minimized, cancelled.Token).Outcome);
            Assert.Equal(captured.ScreenBounds, platform.Observe(original).Window!.ScreenBounds);
            Assert.Equal(SavedWindowState.Normal, platform.Observe(original).Window!.State);
            Assert.Null(platform.ReadNormalBounds(wrong));
        }
        finally { platform.Restore(entry, platform.ReadTopology(), false); platform.ReleaseIdentity(captured.Identity); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeAdmissionRechecksLifetimeOrCancellationAfterPreparation(bool cancel)
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var captured = Assert.IsType<CapturedWindow>(platform.Capture(fixture.Selections[0]).Window); var entry = Entry(captured);
        using var cancellation = new CancellationTokenSource();
        try
        {
            var result = platform.ApplySavedState(entry.WindowId, captured.Identity, new(420, 240, 1040, 640), SavedWindowState.Maximized, cancellation.Token,
                () => { if (cancel) cancellation.Cancel(); else platform.ReleaseIdentity(captured.Identity); });
            Assert.Equal(cancel ? MotionOutcome.Cancelled : MotionOutcome.IdentityMismatch, result.Outcome);
            var actual = new WindowsWindowCatalog().Inspect((nint)captured.Identity.HandleValue, new(Environment.ProcessId))!.Facts;
            Assert.Equal(captured.ScreenBounds, actual.Bounds); Assert.False(actual.IsMinimized); Assert.False(actual.IsMaximized);
        }
        finally
        {
            MovementNativeMethods.SetPropW((nint)captured.Identity.HandleValue, "InfiniteDesktopComposer.Identity." + captured.Identity.LifetimeId.ToString("N"), 1);
            platform.Restore(entry, platform.ReadTopology(), false); platform.ReleaseIdentity(captured.Identity);
        }
    }

    [Theory]
    [InlineData(SavedWindowState.Maximized)]
    [InlineData(SavedWindowState.Minimized)]
    public async Task NormalRestoreCanParkAfterLeavingNonNormalState(SavedWindowState state)
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var captured = Assert.IsType<CapturedWindow>(platform.Capture(fixture.Selections[0]).Window); var entry = Entry(captured);
        try
        {
            Assert.Equal(MotionOutcome.Applied, platform.ApplySavedState(entry.WindowId, captured.Identity, new(420, 240, 1040, 640), state, CancellationToken.None).Outcome);
            var topology = platform.ReadTopology(); var left = (int)topology.Monitors.Max(m => m.Bounds.Right) + 1;
            var parking = new PixelRect(left, 0, left + 620, 400);
            Assert.True(parking.Right <= 30000);
            Assert.Equal(MotionOutcome.Applied, platform.ApplySavedState(entry.WindowId, captured.Identity, parking, SavedWindowState.Normal, CancellationToken.None).Outcome);
            var actual = platform.Observe(captured.Identity).Window!;
            Assert.Equal(SavedWindowState.Normal, actual.State); Assert.Equal(parking, actual.ScreenBounds);
            Assert.DoesNotContain(topology.Monitors, monitor => parking.Left < monitor.Bounds.Right && parking.Right > monitor.Bounds.Left && parking.Top < monitor.Bounds.Bottom && parking.Bottom > monitor.Bounds.Top);
        }
        finally { platform.Restore(entry, platform.ReadTopology(), false); platform.ReleaseIdentity(captured.Identity); }
    }

    [Fact]
    public async Task AdjustedNativeGeometryCannotBeReportedAsExactSavedTarget()
    {
        await using var fixture = await MovementTests.Server.Start(); var platform = Platform();
        var captured = Assert.IsType<CapturedWindow>(platform.Capture(fixture.Selections[0]).Window); var entry = Entry(captured);
        try
        {
            var tiny = new PixelRect(420, 240, 421, 241);
            var result = platform.ApplySavedState(entry.WindowId, captured.Identity, tiny, SavedWindowState.Normal, CancellationToken.None);
            var facts = new WindowsWindowCatalog().Inspect((nint)captured.Identity.HandleValue, new(Environment.ProcessId))!.Facts;
            Assert.Equal(facts.Bounds == tiny ? MotionOutcome.Applied : MotionOutcome.VerificationFailed, result.Outcome);
            Assert.Equal(facts.Bounds, result.ObservedBounds);
            output.WriteLine($"Requested={tiny}; actual={facts.Bounds}; outcome={result.Outcome}.");
        }
        finally { platform.Restore(entry, platform.ReadTopology(), false); platform.ReleaseIdentity(captured.Identity); }
    }

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    public void PhysicalTopAndLeftTaskbarOffsetsConvertWithoutRescalingByDpi(double dpi)
    {
        var monitor = new ProjectionMonitor("primary", new(new(0, 0), new(1920, 1080)), new(new(40, 48), new(1880, 992)), true, new(dpi, dpi));
        var target = new PixelRect(100, 150, 700, 550);
        Assert.True(WindowsWindowMotionPlatform.TrySavedWorkspaceBounds(target, new([monitor]), out var reachable, out var workspace));
        Assert.Equal(target, reachable); Assert.Equal(new PixelRect(60, 102, 660, 502), workspace);
        Assert.True(WindowsWindowMotionPlatform.TryWorkspaceToScreenBounds(workspace, monitor, out var roundtrip));
        Assert.Equal(target, roundtrip);
    }

    [Fact]
    public void NegativeMonitorOriginStaysGlobalInWorkspaceCoordinates()
    {
        var monitor = new ProjectionMonitor("negative", new(new(-1920, -1080), new(1920, 1080)), new(new(-1880, -1032), new(1880, 992)), true);
        var target = new PixelRect(-1700, -900, -1100, -500);
        Assert.True(WindowsWindowMotionPlatform.TrySavedWorkspaceBounds(target, new([monitor]), out var reachable, out var workspace));
        Assert.Equal(target, reachable); Assert.Equal(new PixelRect(-1740, -948, -1140, -548), workspace);
        Assert.True(WindowsWindowMotionPlatform.TryWorkspaceToScreenBounds(workspace, monitor, out var roundtrip)); Assert.Equal(target, roundtrip);
    }

    [Fact]
    public void OffscreenNonNormalRestoreUsesReachableNormalRectangle()
    {
        var monitor = new ProjectionMonitor("primary", new(new(0, 0), new(1920, 1080)), new(new(40, 48), new(1880, 992)), true);
        Assert.True(WindowsWindowMotionPlatform.TrySavedWorkspaceBounds(new(25000, 25000, 25620, 25400), new([monitor]), out var reachable, out var workspace));
        Assert.Equal(new PixelRect(1300, 640, 1920, 1040), reachable);
        Assert.Equal(new PixelRect(1260, 592, 1880, 992), workspace);
    }

    [Fact]
    public void MissingTopologyAndNonIntegralWorkspaceOffsetsAreNotGuessed()
    {
        Assert.False(WindowsWindowMotionPlatform.TrySavedWorkspaceBounds(new(100, 150, 700, 550), new([]), out _, out _));
        var fractional = new ProjectionMonitor("bad", new(new(0, 0), new(1920, 1080)), new(new(.5, 0), new(1919.5, 1040)), true);
        Assert.False(WindowsWindowMotionPlatform.TryWorkspaceToScreenBounds(new(100, 150, 700, 550), fractional, out _));
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
}
