using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public class ManagementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalResizeAndPinnedRestorePreserveGeometryAndMetadata(bool pinned)
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var initial = Assert.Single(controller.Snapshot.Session.Windows);
        var profile = new LaunchProfile(Guid.NewGuid(), "custom.exe");
        var configured = initial.WithAutoLaunch(false).WithLaunchProfile(profile);
        if (pinned) configured = configured.Pin(new(new(100, 100), "stable-monitor"));
        controller.Dispatch(new ReplaceManagedWindows(controller.Snapshot.Version, initial.WorkspaceId, [configured]));
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var original = Assert.Single(journal.Document!.PendingEntries);
        platform.Bounds = new(420, 240, 1020, 640);
        log.Clear(); Pan(controller, 25); await engine.DrainAsync(TestContext.Current.CancellationToken);
        var after = Assert.Single(controller.Snapshot.Session.Windows);
        Assert.Equal(new PixelRect(pinned ? 420 : 395, 240, pinned ? 1020 : 995, 640), platform.Bounds);
        Assert.Equal(600, after.Bounds.Size.Width); Assert.Equal(400, after.Bounds.Size.Height);
        Assert.Equal(configured.Id, after.Id); Assert.Equal(configured.WorkspaceId, after.WorkspaceId);
        Assert.Equal(configured.MatchRule, after.MatchRule); Assert.Same(profile, after.LaunchProfile); Assert.False(after.AutoLaunch);
        Assert.Equal(original, Assert.Single(journal.Document.PendingEntries));
        if (pinned)
        {
            Assert.DoesNotContain("move", log); Assert.Equal("stable-monitor", after.PinState!.MonitorId);
            Assert.Equal(new ScreenPoint(420, 240), after.PinState.Position);
            await engine.SetPinnedAsync(after.Id, false, TestContext.Current.CancellationToken);
            await engine.DrainAsync(TestContext.Current.CancellationToken);
            Assert.Equal(420, platform.Bounds.Left);
        }
        Pan(controller, 10); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(pinned ? 410 : 385, platform.Bounds.Left);
    }

    [Fact]
    public async Task ExternalGeometryStaleCasRetainsBothPendingCameraDeltas()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.Bounds = new(420, 240, 1020, 640);
        platform.AfterObserve = () => { platform.AfterObserve = null; Pan(controller, 75); };
        Pan(controller, 100); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(245, 240, 845, 640), platform.Bounds);
        Assert.Single(log, x => x == "move");
        Pan(controller, 25); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(220, 240, 820, 640), platform.Bounds);
    }

    [Fact]
    public async Task Engine_projects_windows_through_the_host_monitor_camera()
    {
        var log = new List<string>(); var store = Store();
        using var controller = new ComposerController(store, pointer => pointer.X < 1920 ? "monitor-A" : "monitor-B");
        DesktopTopology topology = new([
            new("monitor-A", new(new(0, 0), new(1920, 1080)), new(new(0, 0), new(1920, 1040)), true),
            new("monitor-B", new(new(1920, 0), new(1920, 1080)), new(new(1920, 0), new(1920, 1040)))
        ]);
        var platform = new Platform(log) { Topology = topology };
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(100, 100, 400, 300), platform.Bounds);
        Pan(controller, 100); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(0, 100, 300, 300), platform.Bounds);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task FailedMoveAcknowledgmentCannotInventAConfirmedTarget(bool partial, bool reportBounds)
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.FailMove = true; platform.PartialMove = partial; platform.ReportFailedBounds = reportBounds;
        Pan(controller, 50); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(partial ? 80 : 100, platform.Bounds.Left);
        Assert.Contains(engine.Snapshot.Results, r => r.Outcome == MotionOutcome.VerificationFailed);
        platform.FailMove = false;
        Pan(controller, 25); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(25, platform.Bounds.Left);
        Pan(controller, 10); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(15, platform.Bounds.Left);
    }

    [Theory]
    [InlineData(SavedWindowState.Maximized, true)]
    [InlineData(SavedWindowState.Minimized, true)]
    [InlineData(SavedWindowState.Maximized, false)]
    public async Task RestoredGeometryRetainsOnlyPendingPan(SavedWindowState state, bool sampled)
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var original = Assert.Single(journal.Document!.PendingEntries);
        Pan(controller, 50); await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = state;
        if (sampled) { Pan(controller, 300); await engine.DrainAsync(TestContext.Current.CancellationToken); }
        platform.State = SavedWindowState.Normal; platform.Bounds = new(420, 240, 1020, 640);
        Pan(controller, 25); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(395, 240, 995, 640), platform.Bounds);
        Pan(controller, 10); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(385, 240, 985, 640), platform.Bounds);
        Assert.Equal(original, Assert.Single(journal.Document.PendingEntries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HugeCameraCannotAdmitLossyCapturedOrFirstNormalGeometry(bool firstNormal)
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { Bounds = new(101, 101, 401, 301), State = firstNormal ? SavedWindowState.Minimized : SavedWindowState.Normal };
        var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        if (firstNormal)
        {
            await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
            await engine.DrainAsync(TestContext.Current.CancellationToken);
            platform.State = SavedWindowState.Normal;
        }
        var gesture = Guid.NewGuid(); controller.Dispatch(new BeginPan(gesture, new(0, 0)));
        controller.Dispatch(new EndPan(gesture, new(-1e16, 0)));
        if (firstNormal) await engine.DrainAsync(TestContext.Current.CancellationToken);
        else Assert.Contains(await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken), r => r.Outcome == MotionOutcome.Unrepresentable);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("move", log);
        Assert.Equal(new PixelRect(101, 101, 401, 301), platform.Bounds);
        Assert.Single(journal.Document!.PendingEntries);
        Assert.Contains(engine.Snapshot.Results, r => r.Outcome == MotionOutcome.Unrepresentable);
    }

    [Fact]
    public async Task FirstNormalRebaseLosesStaleCameraCasWithoutSubmittingOldMotion()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { State = SavedWindowState.Minimized, Bounds = new(-32000, -32000, -31800, -31900) };
        var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        platform.State = SavedWindowState.Normal; platform.Bounds = new(420, 240, 1020, 640);
        platform.AfterObserve = () => { platform.AfterObserve = null; Pan(controller, 75); };
        Pan(controller, 100); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(175, controller.Snapshot.Session.Camera.Fallback.Position.X);
        Assert.Equal(new PixelRect(420, 240, 1020, 640), platform.Bounds);
        Assert.DoesNotContain("move", log);
        Pan(controller, 25); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(395, 240, 995, 640), platform.Bounds);
        Assert.Equal(SavedWindowState.Minimized, Assert.Single(journal.Document!.PendingEntries).OriginalState);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4u)]
    [InlineData(11u)]
    public void SavedPlacementRejectsHideAndNonPlacementShowCommands(uint show)
    { Assert.Throws<ArgumentException>(() => new NativePlacementState(0, show, 0, 0, 0, 0, new(0, 0, 100, 100))); }

    [Theory]
    [InlineData(SavedWindowState.Minimized)]
    [InlineData(SavedWindowState.Maximized)]
    public async Task InitiallyNonNormalWindowRebasesOnceAtCurrentCameraBeforeFirstPan(SavedWindowState state)
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { State = state, Bounds = state == SavedWindowState.Minimized ? new(-32000, -32000, -31800, -31900) : new(0, 0, 1920, 1080) };
        var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var initial = Assert.Single(controller.Snapshot.Session.Windows);
        Assert.True(initial.AutoLaunch); Assert.False(initial.CanAutoLaunch);
        Assert.Equal("fixture", initial.MatchRule.ProcessName); Assert.Equal("fixture.exe", initial.MatchRule.ExecutablePath);
        var rule = new WindowMatchRule("custom", "custom.exe", "custom-class", "custom-title", 17, "custom-identity");
        var profile = new LaunchProfile(Guid.NewGuid(), "custom.exe");
        var configured = new WindowPlacement(initial.Id, initial.WorkspaceId, rule, initial.Bounds, initial.State, autoLaunch: false, launchProfile: profile);
        Assert.True(controller.Dispatch(new ReplaceManagedWindows(controller.Snapshot.Version, initial.WorkspaceId, [configured])).Applied);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var original = Assert.Single(journal.Document!.PendingEntries);
        Pan(controller, 200); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("move", log);
        platform.State = SavedWindowState.Normal; platform.Bounds = new(420, 240, 1020, 640);
        Pan(controller, 100); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(420, 240, 1020, 640), platform.Bounds);
        var placement = Assert.Single(controller.Snapshot.Session.Windows);
        Assert.Equal(SavedWindowState.Normal, placement.State);
        Assert.Equal(rule, placement.MatchRule); Assert.Same(profile, placement.LaunchProfile); Assert.False(placement.AutoLaunch);
        Assert.Equal(original, Assert.Single(journal.Document.PendingEntries));
        Pan(controller, 50); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PixelRect(370, 240, 970, 640), platform.Bounds);
        Assert.Equal(original, Assert.Single(journal.Document.PendingEntries));
    }

    [Fact]
    public void RecoveryEntryRejectsMismatchedShowCommand()
    {
        var identity = new NativeWindowIdentity(Guid.NewGuid(), 1, 10, 1000, 1, "fixture.exe", "fixture");
        Assert.Throws<ArgumentException>(() => new RecoveryEntry(Guid.NewGuid(), identity, new(0, 0, 100, 100), new(0, 1, 0, 0, 0, 0, new(0, 0, 100, 100)), SavedWindowState.Minimized));
    }
    [Fact]
    public async Task DurableJournalCompletesBeforeFirstCameraMove()
    {
        var log = new List<string>();
        var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Pan(controller, 200);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.True(log.IndexOf("durable") < log.IndexOf("move"));
        Assert.Equal(-100, platform.Bounds.Left);
    }

    [Fact]
    public async Task JournalFailurePreventsAllMotion()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log) { Fail = true };
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken); Pan(controller, 200); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("move", log); Assert.Equal(ManagementState.JournalBlocked, engine.Snapshot.State);
    }

    [Fact]
    public async Task IncompleteDurableWriteCannotPublishBindingsOrMove()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log) { WriteGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        var managing = engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await journal.WriteEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Pan(controller, 200); Assert.Empty(engine.Snapshot.ManagedWindowIds); Assert.Empty(log);
        journal.WriteGate.SetResult(); await managing; await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal("durable", log[0]); Assert.Single(engine.Snapshot.ManagedWindowIds);
        // Selection captured actual bounds; a camera change before admission does not jump it.
        Assert.Equal(100, platform.Bounds.Left);
    }

    [Fact]
    public async Task CancellationAfterCaptureReleasesNewMarkerWithoutWriting()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var platform = new Platform(log) { AfterCapture = cancellation.Cancel }; var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.ManageAsync([new(1, 10, "fixture.exe", "fixture"), new(2, 10, "fixture.exe", "fixture")], cancellation.Token));
        Assert.Equal(new[] { "release" }, log); Assert.Null(journal.Document);
    }

    [Fact]
    public async Task RecoveryLatchedWhileJournalingKeepsObligationsWithoutPublishing()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log) { WriteGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        var managing = engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await journal.WriteEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        engine.RequestRecovery(); journal.WriteGate.SetResult();
        Assert.Equal(MotionOutcome.Blocked, (await managing)[0].Outcome);
        Assert.Single(journal.Document!.PendingEntries); Assert.Empty(controller.Snapshot.Session.Windows);
        Assert.DoesNotContain("move", log); Assert.DoesNotContain("release", log);
        await engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(0, engine.Snapshot.PendingRecoveryCount);
    }

    [Fact]
    public async Task DifferentWorkspaceNeverMovesOldManagedWindows()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        controller.Dispatch(new SwitchWorkspace(new(new(Guid.NewGuid(), "other"), new CameraState(new(500, 500), 1), [])));
        Pan(controller, 200); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("move", log);
        await engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(700, controller.Snapshot.Session.Camera.Fallback.Position.X);
    }

    [Fact]
    public async Task ReentrantPublicationDoesNotApplyAnOlderCamera()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        var reentered = false;
        store.Changed += (_, state) =>
        {
            if (state.Mode == ComposerMode.Panning && state.Session.Camera.Fallback.Position.X == 100 && !reentered)
            { reentered = true; controller.Dispatch(new EndPan(state.OperationId!.Value, new(-250, 0))); }
        };
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        var id = Guid.NewGuid(); controller.Dispatch(new BeginPan(id, new(0, 0))); controller.Dispatch(new MovePan(id, new(-100, 0)));
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.True(reentered); Assert.Equal(-150, platform.Bounds.Left); Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
    }

    internal static ComposerStateStore Store() => new(new(new(Guid.NewGuid(), "test"), new CameraState(new(0, 0), 1), []));
    internal static void Pan(ComposerController controller, int distance)
    { var id = Guid.NewGuid(); controller.Dispatch(new BeginPan(id, new(0, 0))); controller.Dispatch(new EndPan(id, new(-distance, 0))); }
    [Fact]
    public async Task RecoveryWaitsForEnteredBatchAndNeverAllowsStaleMotionAfterRestore()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { BlockMove = true }; var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Pan(controller, 200);
        await platform.MoveEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        engine.RequestRecovery(); var restore = engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken);
        Pan(controller, 400); platform.MoveRelease.SetResult();
        await restore; await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "durable", "move", "restore", "durable", "release" }, log);
        Assert.Equal(0, engine.Snapshot.PendingRecoveryCount);
    }

    [Fact]
    public async Task JournalMustAcknowledgeRestoreBeforeMarkerReleaseAndRetryIsSafe()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        journal.Fail = true;
        var failed = await engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(failed, r => r.Outcome == MotionOutcome.JournalFailure);
        Assert.DoesNotContain("release", log); Assert.Equal(1, engine.Snapshot.PendingRecoveryCount);
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
        journal.Fail = false;
        await engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("release", log.Last()); Assert.Equal(0, engine.Snapshot.PendingRecoveryCount);
    }

    [Fact]
    public async Task StartupJournalRequiresExplicitConsentAndDisposeDoesNotRestoreIt()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        journal.Document = new(1, Guid.NewGuid(), store.Snapshot.Session.Workspace.Id, DateTimeOffset.UtcNow, new CameraState(new(20, 30), 1),
            [new(Guid.NewGuid(), platform.Identity, platform.Bounds, new(0, 1, 0, 0, 0, 0, platform.Bounds), SavedWindowState.Normal)]);
        var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagementState.RecoveryRequired, engine.Snapshot.State);
        Assert.Equal(MotionOutcome.Blocked, (await engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken))[0].Outcome);
        Assert.Equal(MotionOutcome.Blocked, (await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken))[0].Outcome);
        await engine.DisposeAsync(); Assert.Empty(log);
        await using var confirmed = new WindowManagementEngine(controller, store, platform, journal);
        await confirmed.InitializeAsync(TestContext.Current.CancellationToken);
        await confirmed.RestoreAsync(true, TestContext.Current.CancellationToken);
        Assert.Contains("restore", log); Assert.Equal(20, controller.Snapshot.Session.Camera.Fallback.Position.X);
    }

    [Theory]
    [InlineData(JournalReadKind.Unreadable)]
    [InlineData(JournalReadKind.UnsupportedVersion)]
    public async Task UnknownJournalNeverOverwritesOrMoves(JournalReadKind kind)
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        await using var engine = new WindowManagementEngine(controller, store, new Platform(log), new Journal(log) { ReadKind = kind });
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.RestoreAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal(ManagementState.JournalBlocked, engine.Snapshot.State); Assert.Empty(log);
    }

    [Fact]
    public async Task LatestBurstIsBoundedAndFinalNormalCameraIsApplied()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { BlockMove = true };
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Pan(controller, 10); await platform.MoveEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var id = Guid.NewGuid(); controller.Dispatch(new BeginPan(id, new(0, 0)));
        for (var i = 1; i <= 10000; i++) controller.Dispatch(new MovePan(id, new(-i / 10.0, 0)));
        controller.Dispatch(new EndPan(id, new(-300, 0)));
        platform.BlockMove = false; platform.MoveRelease.SetResult();
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(-210, platform.Bounds.Left);
        Assert.Equal(2, log.Count(s => s == "move")); Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
    }

    [Fact]
    public async Task LiveOverviewBlocksOldPendingMotion()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { BeforeTopology = () => controller.Dispatch(new EnterOverview()) };
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Pan(controller, 200); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("move", log); Assert.Equal(ComposerMode.Overview, controller.Snapshot.Mode);
    }

    [Fact]
    public async Task PinUsesActualLocationAndUnpinHasNoJump()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        var selected = await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        var id = selected[0].WindowId;
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        var initial = Assert.Single(controller.Snapshot.Session.Windows);
        var rule = new WindowMatchRule("custom", "custom.exe", "custom-class", "custom-title", 17, "custom-identity");
        var profile = new LaunchProfile(Guid.NewGuid(), "custom.exe");
        var configured = new WindowPlacement(initial.Id, initial.WorkspaceId, rule, initial.Bounds, initial.State, autoLaunch: false, launchProfile: profile);
        Assert.True(controller.Dispatch(new ReplaceManagedWindows(controller.Snapshot.Version, initial.WorkspaceId, [configured])).Applied);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        // Native resize/drag not yet reflected in the model.
        platform.Bounds = new(500, 120, 800, 320);
        await engine.SetPinnedAsync(id, true, TestContext.Current.CancellationToken);
        Pan(controller, 200); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(500, platform.Bounds.Left);
        await engine.SetPinnedAsync(id, true, TestContext.Current.CancellationToken);
        await engine.SetPinnedAsync(id, false, TestContext.Current.CancellationToken);
        await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(500, platform.Bounds.Left);
        Assert.Single(journal.Document!.PendingEntries); Assert.Equal(100, journal.Document.PendingEntries[0].OriginalScreenBounds.Left);
        Pan(controller, 200); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(300, platform.Bounds.Left);
        var after = Assert.Single(controller.Snapshot.Session.Windows);
        Assert.Equal(rule, after.MatchRule); Assert.Same(profile, after.LaunchProfile); Assert.False(after.AutoLaunch);
    }

    [Fact]
    public async Task RepeatedSelectionDoesNotCaptureOrJournalAgain()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log); var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture"), new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Assert.Single(journal.Document!.PendingEntries); Assert.Single(engine.Snapshot.ManagedWindowIds); Assert.Equal(1, platform.Captures);
        Assert.Single(log, s => s == "durable");
    }

    [Fact]
    public async Task EmptyOldJournalStartsNewSessionAtCurrentCamera()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var journal = new Journal(log) { Document = new(1, Guid.NewGuid(), store.Snapshot.Session.Workspace.Id, DateTimeOffset.UtcNow, new CameraState(new(999, 999), 1), []) };
        var oldSession = journal.Document.SessionId;
        await using var engine = new WindowManagementEngine(controller, store, new Platform(log), journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        Pan(controller, 20);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Assert.Equal(20, journal.Document!.OriginalCamera.Position.X); Assert.NotEqual(oldSession, journal.Document.SessionId);
    }

    [Fact]
    public async Task EmptyTopologyPreservesUnresolvedRecovery()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log) { Topology = new([]) }; var journal = new Journal(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Pan(controller, 20); await engine.DrainAsync(TestContext.Current.CancellationToken);
        var restored = await engine.RestoreAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(MotionOutcome.NoMonitors, restored[0].Outcome); Assert.Single(journal.Document!.PendingEntries);
        Assert.DoesNotContain("restore", log); Assert.DoesNotContain("release", log);
    }

    [Fact]
    public async Task FarWindowParksWithinBoundedAreaOutsideAllMonitors()
    {
        var log = new List<string>(); var store = Store(); using var controller = new ComposerController(store);
        var platform = new Platform(log);
        await using var engine = new WindowManagementEngine(controller, store, platform, new Journal(log));
        await engine.InitializeAsync(TestContext.Current.CancellationToken);
        await engine.ManageAsync([new(1, 10, "fixture.exe", "fixture")], TestContext.Current.CancellationToken);
        Pan(controller, 1000000); await engine.DrainAsync(TestContext.Current.CancellationToken);
        Assert.InRange(platform.Bounds.Left, -30000, 30000); Assert.InRange(platform.Bounds.Right, -30000, 30000);
        Assert.False(platform.Bounds.Intersects(new(0, 0, 1920, 1080))); Assert.Equal(300, platform.Bounds.Width);
    }

    [Fact]
    public void ManagedControllerCommandsRejectStaleModeWorkspaceAndDuplicateIds()
    {
        var store = Store(); using var controller = new ComposerController(store); var s = controller.Snapshot; var ws = s.Session.Workspace.Id;
        var placement = new WindowPlacement(Guid.NewGuid(), ws, new("fixture"), new(new(0, 0), new(100, 100)));
        Assert.False(controller.Dispatch(new ReplaceManagedWindows(99, ws, [])).Applied);
        Assert.False(controller.Dispatch(new ReplaceManagedWindows(s.Version, Guid.NewGuid(), [])).Applied);
        Assert.False(controller.Dispatch(new ReplaceManagedWindows(s.Version, ws, [placement, placement])).Applied);
        Assert.True(controller.Dispatch(new ReplaceManagedWindows(s.Version, ws, [placement])).Applied);
        controller.Dispatch(new EnterOverview());
        Assert.False(controller.Dispatch(new ReplaceManagedWindows(controller.Snapshot.Version, ws, [])).Applied);
        controller.Dispatch(new RequestRecovery());
        Assert.False(controller.Dispatch(new ReplaceManagedWindows(controller.Snapshot.Version, ws, [])).Applied);
        Assert.False(controller.Dispatch(new FinishManagedRecovery(0, ws, s.Session.Camera.Fallback)).Applied);
        Assert.True(controller.Dispatch(new FinishManagedRecovery(controller.Snapshot.Version, ws, s.Session.Camera.Fallback)).Applied);
        Assert.Empty(controller.Snapshot.Session.Windows);
        var gesture = Guid.NewGuid(); controller.Dispatch(new BeginPan(gesture, new(0, 0))); controller.Dispatch(new RequestRecovery());
        controller.Dispatch(new FinishManagedRecovery(controller.Snapshot.Version, ws, s.Session.Camera.Fallback));
        Assert.False(controller.Dispatch(new MovePan(gesture, new(500, 500))).Applied);
    }

    internal sealed class Platform(List<string> log) : IWindowMotionPlatform, IWindowLifetimeVerifier
    {
        public PixelRect Bounds = new(100, 100, 400, 300);
        public NativeWindowIdentity Identity = new(Guid.NewGuid(), 1, 10, 1000, 1, "fixture.exe", "fixture");
        public int Captures;
        public MotionOutcome ObservationOutcome = MotionOutcome.Applied;
        public bool LifetimeClosed;
        public MotionOutcome RestoreOutcome = MotionOutcome.Applied;
        public SavedWindowState State = SavedWindowState.Normal;
        public bool BlockMove;
        public bool FailMove;
        public bool PartialMove;
        public bool ReportFailedBounds = true;
        public Action? BeforeTopology;
        public Action? AfterCapture;
        public Action? AfterObserve;
        public DesktopTopology? Topology;
        public TaskCompletionSource MoveEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource MoveRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CaptureResult Capture(WindowSelection selection) { Captures++; var result = Observed(); AfterCapture?.Invoke(); return result; }
        private CaptureResult Observed() => new(new(Identity, Bounds, new(0, State == SavedWindowState.Normal ? 1u : State == SavedWindowState.Minimized ? 2u : 3u, 0, 0, 0, 0, Bounds), State), MotionOutcome.Applied);
        public CaptureResult Observe(NativeWindowIdentity identity) { var result = ObservationOutcome == MotionOutcome.Applied ? Observed() : new CaptureResult(null, ObservationOutcome); AfterObserve?.Invoke(); return result; }
        public DesktopTopology ReadTopology() { BeforeTopology?.Invoke(); return Topology ?? new([new("primary", new(new(0, 0), new(1920, 1080)), new(new(0, 0), new(1920, 1040)), true)]); }
        public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken)
        { log.Add("move"); MoveEntered.TrySetResult(); if (BlockMove) MoveRelease.Task.GetAwaiter().GetResult(); if (FailMove) { if (PartialMove) Bounds = new(80, 100, 380, 300); return moves.Select(m => new MotionResult(m.WindowId, MotionOutcome.VerificationFailed, ObservedBounds: ReportFailedBounds ? Bounds : null)).ToArray(); } Bounds = moves[0].Target; return moves.Select(m => new MotionResult(m.WindowId, MotionOutcome.Applied, ObservedBounds: m.Target)).ToArray(); }
        public MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup)
        { log.Add("restore"); if (RestoreOutcome == MotionOutcome.Applied) Bounds = entry.OriginalScreenBounds; return new(entry.WindowId, RestoreOutcome); }
        public void ReleaseIdentity(NativeWindowIdentity identity) => log.Add("release");
        public bool IsLifetimeClosed(NativeWindowIdentity identity) => LifetimeClosed;
    }
    internal sealed class Journal(List<string> log) : IRecoveryJournal
    {
        public RecoveryDocument? Document; public bool Fail;
        public JournalReadKind? ReadKind;
        public TaskCompletionSource? WriteGate;
        public TaskCompletionSource WriteEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<JournalReadResult> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(new JournalReadResult(ReadKind ?? (Document is null ? JournalReadKind.Missing : JournalReadKind.Valid), Document));
        public async Task WriteAsync(RecoveryDocument document, CancellationToken cancellationToken)
        { WriteEntered.TrySetResult(); if (WriteGate is { } block) await block.Task.WaitAsync(cancellationToken); if (Fail) throw new IOException("injected"); Document = document; log.Add("durable"); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
