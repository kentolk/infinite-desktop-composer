using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class MovementTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task OwnedMaximizeRestoreRetainsNewGeometryAndOnlyPendingPan(bool sampledMaximize, bool pinned)
    {
        await using var fixture = await Server.Start(disableTransitions: true);
        var cancellation = TestContext.Current.CancellationToken;
        using var platform = new MovementTracePlatform(new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId)),
            $"sampled-{sampledMaximize}-pinned-{pinned}");
        output.WriteLine("Movement trace: " + platform.TracePath);
        platform.Record("FixtureDwmTransitionSetting", new { fixture.TransitionsDisabled, fixture.TransitionHResults, BeforeFirstShow = true });
        var store = new ComposerStateStore(new(new(Guid.NewGuid(), "Restore regression fixture"), new CameraState(new(0, 0), 1), []));
        using var controller = new ComposerController(store);
        var journal = new AtomicFileRecoveryJournal(Path.Combine(fixture.Directory, "restore-regression.json"));
        await using var engine = new WindowManagementEngine(controller, store, platform, journal);
        platform.Attach(store, engine);
        await engine.InitializeAsync(cancellation);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(await engine.ManageAsync([fixture.Selections[0]], cancellation)).Outcome);
        await engine.DrainAsync(cancellation);
        var original = Assert.Single((await journal.ReadAsync(cancellation)).Document!.PendingEntries);
        var handle = (nint)original.Identity.HandleValue;
        Assert.Equal(fixture.Process.Id, original.Identity.ProcessId);
        Assert.Equal(fixture.StartTime.ToFileTimeUtc(), original.Identity.ProcessCreationFileTimeUtc);
        try
        {
            PanOwned(controller, 200); await engine.DrainAsync(cancellation);
            Assert.Equal(Shift(original.OriginalScreenBounds, -200, 0), platform.Observe(original.Identity).Window!.ScreenBounds);
            if (pinned)
            {
                Assert.Equal(MotionOutcome.Applied, (await engine.SetPinnedAsync(original.WindowId, true, cancellation)).Outcome);
                await engine.DrainAsync(cancellation);
            }
            // Only this directly launched, identity-verified cross-process fixture is shown.
            platform.Record("ShowWindowRequest", new { Command = 3 });
            ShowWindow(handle, 3);
            await Server.Until(() => platform.Observe(original.Identity).Window?.State == SavedWindowState.Maximized);
            if (sampledMaximize)
            {
                PanOwned(controller, 300); await engine.DrainAsync(cancellation);
                Assert.Equal(SavedWindowState.Maximized, platform.Observe(original.Identity).Window!.State);
            }
            platform.Record("ShowWindowRequest", new { Command = 9 });
            ShowWindow(handle, 9);
            await Server.Until(() => platform.Observe(original.Identity).Window?.State == SavedWindowState.Normal);
            // Normal state can be published before Windows finishes its restore-position messages.
            // Set the external-drag precondition only after that owned native transition settles;
            // no engine frame runs here, preserving the unsampled-maximize regression.
            await Server.UntilBoundsSettle(() => platform.Observe(original.Identity).Window is { State: SavedWindowState.Normal } normal
                ? normal.ScreenBounds : null);
            var restored = new PixelRect(420, 240, 1020, 640);
            platform.Record("ExternalSetWindowPosRequest", restored);
            Assert.True(SetWindowPos(handle, 0, restored.Left, restored.Top, (int)restored.Width, (int)restored.Height, 0x14));
            await Server.Until(() => platform.Observe(original.Identity).Window?.ScreenBounds == restored);
            // No engine frame runs between maximize and restore in the unsampled case.
            platform.Record("BeforePostRestorePan", new { Controller = controller.Snapshot, Management = engine.Snapshot });
            PanOwned(controller, 100); await engine.DrainAsync(cancellation);
            var expected = pinned ? restored : Shift(restored, -100, 0);
            var actual = platform.Observe(original.Identity).Window!.ScreenBounds;
            platform.Record("AfterPostRestorePan", new { expected, actual, Controller = controller.Snapshot, Management = engine.Snapshot });
            Assert.True(expected == actual, $"sampled={sampledMaximize}, pinned={pinned}; restored={restored}; expected={expected}; actual={actual}; trace={platform.TracePath}");
            PanOwned(controller, 25); await engine.DrainAsync(cancellation);
            Assert.Equal(pinned ? restored : Shift(restored, -125, 0), platform.Observe(original.Identity).Window!.ScreenBounds);
            if (pinned)
            {
                Assert.Equal(MotionOutcome.Applied, (await engine.SetPinnedAsync(original.WindowId, false, cancellation)).Outcome);
                await engine.DrainAsync(cancellation);
                PanOwned(controller, 25); await engine.DrainAsync(cancellation);
                Assert.Equal(Shift(restored, -25, 0), platform.Observe(original.Identity).Window!.ScreenBounds);
            }
            Assert.Equal(original, Assert.Single((await journal.ReadAsync(cancellation)).Document!.PendingEntries));
            Assert.Equal(MotionOutcome.Applied, Assert.Single(await engine.RestoreAsync(false, cancellation)).Outcome);
            var recovered = new WindowsWindowCatalog().Inspect(handle, new(Environment.ProcessId))!.Facts.Bounds;
            Assert.Equal(original.OriginalScreenBounds, recovered);
            Assert.Empty((await journal.ReadAsync(cancellation)).Document!.PendingEntries);
        }
        catch (Exception error)
        {
            platform.Record("Failure", new { Error = error.ToString(), Controller = controller.Snapshot, Management = engine.Snapshot });
            throw;
        }
        finally
        {
            // Recovery is attempted even when a regression assertion fails.
            await engine.RestoreAsync(false, CancellationToken.None);
        }
    }

    private static void PanOwned(ComposerController controller, int distance)
    {
        var gesture = Guid.NewGuid();
        Assert.True(controller.Dispatch(new BeginPan(gesture, new(0, 0))).Applied);
        Assert.True(controller.Dispatch(new EndPan(gesture, new(-distance, 0))).Applied);
    }

    [Fact]
    public async Task BatchRevalidatesEachPreparedWindowAndStillMovesValidSibling()
    {
        await using var fixture = await Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var windows = fixture.Selections.Select(s => platform.Capture(s).Window!).ToArray();
        var moves = windows.Select(w => new NativeMove(Guid.NewGuid(), w.Identity, Shift(w.ScreenBounds, 200, 0))).ToArray();
        var property = "InfiniteDesktopComposer.Identity." + windows[0].Identity.LifetimeId.ToString("N");
        try
        {
            var results = platform.MoveBatch(moves, TestContext.Current.CancellationToken,
                () => MovementNativeMethods.RemovePropW((nint)windows[0].Identity.HandleValue, property));
            Assert.Equal(MotionOutcome.IdentityMismatch, results[0].Outcome);
            Assert.Equal(MotionOutcome.Applied, results[1].Outcome);
            var catalog = new WindowsWindowCatalog();
            Assert.Equal(windows[0].ScreenBounds, catalog.Inspect((nint)windows[0].Identity.HandleValue, new(Environment.ProcessId))!.Facts.Bounds);
            Assert.Equal(moves[1].Target, platform.Observe(windows[1].Identity).Window!.ScreenBounds);
        }
        finally
        {
            MovementNativeMethods.SetPropW((nint)windows[0].Identity.HandleValue, property, 1);
            foreach (var window in windows) { platform.Restore(Entry(window), platform.ReadTopology(), false); platform.ReleaseIdentity(window.Identity); }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyAllocatedBatchAfterRevocationOrCancellationDoesNotMoveOwnedWindows(bool cancel)
    {
        await using var fixture = await Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var windows = fixture.Selections.Select(s => platform.Capture(s).Window!).ToArray();
        var moves = windows.Select(w => new NativeMove(Guid.NewGuid(), w.Identity, Shift(w.ScreenBounds, 200, 0))).ToArray();
        using var cancellation = new CancellationTokenSource();
        try
        {
            var results = platform.MoveBatch(moves, cancellation.Token, () =>
            {
                if (cancel) cancellation.Cancel();
                else foreach (var window in windows) platform.ReleaseIdentity(window.Identity);
            });
            Assert.All(results, r => Assert.Equal(cancel ? MotionOutcome.Cancelled : MotionOutcome.IdentityMismatch, r.Outcome));
            var catalog = new WindowsWindowCatalog();
            foreach (var window in windows)
                Assert.Equal(window.ScreenBounds, catalog.Inspect((nint)window.Identity.HandleValue, new(Environment.ProcessId))!.Facts.Bounds);
            foreach (var window in windows)
                Assert.True(MovementNativeMethods.SetPropW((nint)window.Identity.HandleValue,
                    "InfiniteDesktopComposer.Identity." + window.Identity.LifetimeId.ToString("N"), 1));
            Assert.All(platform.MoveBatch(moves, TestContext.Current.CancellationToken), r => Assert.Equal(MotionOutcome.Applied, r.Outcome));
        }
        finally
        {
            foreach (var window in windows) { platform.Restore(Entry(window), platform.ReadTopology(), false); platform.ReleaseIdentity(window.Identity); }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task JournalWriterHonorsReaderByteBoundaryAndPreservesPriorDocument(int offset)
    {
        const int limit = 16 * 1024 * 1024;
        var directory = Path.Combine(Path.GetTempPath(), "IDC-journal-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "recovery.json");
        try
        {
            await using var journal = new AtomicFileRecoveryJournal(path);
            var original = Document(); await journal.WriteAsync(original, TestContext.Current.CancellationToken);
            var oldBytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            // Every string remains within the model's 32768 character bound and entries below 10000.
            var entries = Enumerable.Range(0, 300).Select(_ =>
            {
                var e = original.PendingEntries[0];
                return new RecoveryEntry(Guid.NewGuid(), new(Guid.NewGuid(), e.Identity.HandleValue, e.Identity.ProcessId,
                    e.Identity.ProcessCreationFileTimeUtc, e.Identity.ThreadId, @"C:\" + new string('x', 30000), new string('c', 24000)),
                    e.OriginalScreenBounds, e.OriginalPlacement, e.OriginalState);
            }).ToList();
            RecoveryDocument Sized() => new(1, original.SessionId, original.WorkspaceId, original.CreatedUtc, original.OriginalCamera, entries);
            var first = Sized();
            var size = JsonSerializer.SerializeToUtf8Bytes(first, new JsonSerializerOptions { WriteIndented = true }).Length;
            var extra = limit + offset - size;
            Assert.InRange(extra, 1, entries.Count * 8000);
            for (var i = 0; extra > 0; i++)
            {
                var count = Math.Min(8000, extra); extra -= count;
                var e = entries[i];
                entries[i] = new(e.WindowId, new(e.Identity.LifetimeId, e.Identity.HandleValue, e.Identity.ProcessId,
                    e.Identity.ProcessCreationFileTimeUtc, e.Identity.ThreadId, e.Identity.ExecutablePath, e.Identity.ClassName + new string('a', count)),
                    e.OriginalScreenBounds, e.OriginalPlacement, e.OriginalState);
            }
            var sized = Sized();
            Assert.Equal(limit + offset, JsonSerializer.SerializeToUtf8Bytes(sized, new JsonSerializerOptions { WriteIndented = true }).Length);
            if (offset > 0)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => journal.WriteAsync(sized, TestContext.Current.CancellationToken));
                Assert.Equal(oldBytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
                Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            }
            else
            {
                await journal.WriteAsync(sized, TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Valid, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task NormalPanningSkipsMinimizedAndMaximizedOwnedWindowsAndEmergencyRestoresNormal()
    {
        await using var fixture = await Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var capture = platform.Capture(fixture.Selections[0]).Window!;
        var original = Entry(capture);
        try
        {
            foreach (var show in new uint[] { 2, 3 })
            {
                var raw = MovementNativeMethods.Placement.Empty();
                Assert.True(MovementNativeMethods.GetWindowPlacement((nint)capture.Identity.HandleValue, ref raw));
                raw.ShowCommand = show; raw.Flags &= ~4u;
                Assert.True(MovementNativeMethods.SetWindowPlacement((nint)capture.Identity.HandleValue, in raw));
                Assert.Equal(show == 2 ? SavedWindowState.Minimized : SavedWindowState.Maximized, platform.Observe(capture.Identity).Window!.State);
                Assert.Equal(MotionOutcome.NonNormal, platform.MoveBatch([new(original.WindowId, capture.Identity, Shift(capture.ScreenBounds, 200, 0))], TestContext.Current.CancellationToken)[0].Outcome);
                Assert.Equal(MotionOutcome.Applied, platform.Restore(original, platform.ReadTopology(), false).Outcome);
                Assert.Equal(capture.ScreenBounds, platform.Observe(capture.Identity).Window!.ScreenBounds);
            }
        }
        finally { platform.Restore(original, platform.ReadTopology(), false); platform.ReleaseIdentity(capture.Identity); }
    }
    [Fact]
    public async Task RecoveryFitsOwnedWindowIntoSyntheticCurrentWorkAreaWithoutResizing()
    {
        await using var fixture = await Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var capture = platform.Capture(fixture.Selections[0]).Window!;
        try
        {
            var synthetic = new DesktopTopology([new ProjectionMonitor("synthetic", new(new(900, 400), new(1500, 1000)), new(new(1000, 500), new(1200, 800)), true)]);
            var result = platform.Restore(Entry(capture), synthetic, false);
            Assert.Equal(MotionOutcome.Applied, result.Outcome);
            Assert.Equal(new PixelRect(1000, 500, 1520, 820), platform.Observe(capture.Identity).Window!.ScreenBounds);
            Assert.Equal(capture.ScreenBounds.Width, result.ObservedBounds!.Value.Width);
        }
        finally { platform.Restore(Entry(capture), platform.ReadTopology(), false); platform.ReleaseIdentity(capture.Identity); }
    }
    [Fact]
    public async Task RecoveryFallbackRequiresUniqueOriginalProcessLifetimeNonce()
    {
        await using var fixture = await Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var first = platform.Capture(fixture.Selections[0]).Window!;
        var second = platform.Capture(fixture.Selections[1]).Window!;
        var identity = first.Identity;
        var missingHandle = new NativeWindowIdentity(identity.LifetimeId, -12345, identity.ProcessId, identity.ProcessCreationFileTimeUtc,
            identity.ThreadId, identity.ExecutablePath, identity.ClassName);
        var entry = new RecoveryEntry(Guid.NewGuid(), missingHandle, first.ScreenBounds, first.Placement, first.State);
        var property = "InfiniteDesktopComposer.Identity." + identity.LifetimeId.ToString("N");
        try
        {
            Assert.Equal(MotionOutcome.Applied, platform.Restore(entry, platform.ReadTopology(), true).Outcome);
            Assert.True(MovementNativeMethods.SetPropW((nint)second.Identity.HandleValue, property, 1));
            Assert.Equal(MotionOutcome.Ambiguous, platform.Restore(entry, platform.ReadTopology(), true).Outcome);
            Assert.Equal(second.ScreenBounds, platform.Observe(second.Identity).Window!.ScreenBounds);
            MovementNativeMethods.RemovePropW((nint)second.Identity.HandleValue, property);
            platform.ReleaseIdentity(identity);
            Assert.Equal(MotionOutcome.NotFound, platform.Restore(entry, platform.ReadTopology(), true).Outcome);
        }
        finally
        {
            MovementNativeMethods.RemovePropW((nint)second.Identity.HandleValue, property);
            platform.ReleaseIdentity(first.Identity); platform.ReleaseIdentity(second.Identity);
        }
    }
    [Fact]
    public async Task CrossProcessBatchPreservesFocusAndZOrderAndRejectsStaleNonceOrProcessLifetime()
    {
        await using var fixture = await Server.Start();
        var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
        var captures = fixture.Selections.Select(s => platform.Capture(s)).ToArray();
        Assert.All(captures, c => Assert.True(c.Window is not null, c.Outcome + " " + c.Message));
        var windows = captures.Select(c => c.Window!).ToArray();
        var foreground = GetForegroundWindow();
        var previous = windows.Select(w => GetWindow((nint)w.Identity.HandleValue, 3)).ToArray();
        try
        {
            var moves = windows.Select(w => new NativeMove(Guid.NewGuid(), w.Identity, Shift(w.ScreenBounds, 200, 0))).ToArray();
            Assert.All(platform.MoveBatch(moves, TestContext.Current.CancellationToken), r => Assert.Equal(MotionOutcome.Applied, r.Outcome));
            Assert.Equal(foreground, GetForegroundWindow());
            for (var i = 0; i < windows.Length; i++) Assert.Equal(previous[i], GetWindow((nint)windows[i].Identity.HandleValue, 3));
            var first = windows[0];
            var wrongLifetime = new NativeWindowIdentity(Guid.NewGuid(), first.Identity.HandleValue, first.Identity.ProcessId,
                first.Identity.ProcessCreationFileTimeUtc, first.Identity.ThreadId, first.Identity.ExecutablePath, first.Identity.ClassName);
            Assert.Equal(MotionOutcome.IdentityMismatch, platform.MoveBatch([new(Guid.NewGuid(), wrongLifetime, first.ScreenBounds)], TestContext.Current.CancellationToken)[0].Outcome);
            var wrongStart = new NativeWindowIdentity(first.Identity.LifetimeId, first.Identity.HandleValue, first.Identity.ProcessId,
                first.Identity.ProcessCreationFileTimeUtc + 1, first.Identity.ThreadId, first.Identity.ExecutablePath, first.Identity.ClassName);
            Assert.Equal(MotionOutcome.IdentityMismatch, platform.Observe(wrongStart).Outcome);
            Assert.Equal(MotionOutcome.Unrepresentable, platform.MoveBatch([new(Guid.NewGuid(), first.Identity, new(29900, 0, 30500, 500))], TestContext.Current.CancellationToken)[0].Outcome);
            Assert.Equal(Shift(first.ScreenBounds, 200, 0), platform.Observe(first.Identity).Window!.ScreenBounds);
            Assert.Equal(MotionOutcome.NoMonitors, platform.Restore(Entry(first), new([]), false).Outcome);
        }
        finally
        {
            foreach (var window in windows) { Assert.Equal(MotionOutcome.Applied, platform.Restore(Entry(window), platform.ReadTopology(), false).Outcome); platform.ReleaseIdentity(window.Identity); }
        }
        Assert.Equal(MotionOutcome.IdentityMismatch, platform.Observe(windows[0].Identity).Outcome);
    }

    [Fact]
    public async Task AtomicJournalRoundTripsAndRejectsCorruptionUnknownVersionMissingFieldsAndConcurrentLease()
    {
        var directory = Path.Combine(Path.GetTempPath(), "IDC-journal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "recovery.json");
        try
        {
            await using (var journal = new AtomicFileRecoveryJournal(path))
            {
                Assert.Equal(JournalReadKind.Missing, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                Assert.Throws<IOException>(() => new AtomicFileRecoveryJournal(path));
                var document = Document();
                await journal.WriteAsync(document, TestContext.Current.CancellationToken);
                var read = await journal.ReadAsync(TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Valid, read.Kind);
                Assert.Equal(document.PendingEntries[0], Assert.Single(read.Document!.PendingEntries));
                Assert.DoesNotContain("Handle\":", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
                var validBytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
                using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => journal.WriteAsync(document, cancellation.Token));
                Assert.Equal(validBytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
                await File.WriteAllTextAsync(path, System.Text.Encoding.UTF8.GetString(validBytes).Replace("\"ShowCommand\": 1", "\"ShowCommand\": 0"), TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Unreadable, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                await File.WriteAllTextAsync(path, System.Text.Encoding.UTF8.GetString(validBytes).Replace("\"OriginalState\": 0", "\"OriginalState\": 2"), TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Unreadable, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                await File.WriteAllTextAsync(path, "{\"SchemaVersion\":99}", TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.UnsupportedVersion, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                await File.WriteAllTextAsync(path, "{\"SchemaVersion\":1}", TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Unreadable, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                await File.WriteAllTextAsync(path, "broken", TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Unreadable, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                await journal.WriteAsync(document, TestContext.Current.CancellationToken);
                Assert.Equal(JournalReadKind.Valid, (await journal.ReadAsync(TestContext.Current.CancellationToken)).Kind);
                // A sharing violation at atomic replacement preserves prior bytes.
                using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    await Assert.ThrowsAsync<IOException>(() => journal.WriteAsync(new(1, document.SessionId, document.WorkspaceId, document.CreatedUtc, document.OriginalCamera, []), TestContext.Current.CancellationToken));
                Assert.Equal(validBytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
            }
            await using var reopened = new AtomicFileRecoveryJournal(path);
            Assert.Equal(JournalReadKind.Valid, (await reopened.ReadAsync(TestContext.Current.CancellationToken)).Kind);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CrashedOwnedManagerLeavesFixtureAliveAndDurableNonceRestoresFromFreshAdapter()
    {
        await using var fixture = await Server.Start();
        var journalPath = Path.Combine(fixture.Directory, "recovery.json");
        var movedPath = Path.Combine(fixture.Directory, "moved.json");
        using var driver = Server.Launch("--movement-crash-driver", "--fixture-ready", fixture.ReadyFile, "--journal", journalPath, "--moved-file", movedPath);
        var driverStart = driver.StartTime.ToUniversalTime();
        try
        {
            await Server.Until(() => File.Exists(movedPath) || File.Exists(movedPath + ".error") || driver.HasExited);
            Assert.True(File.Exists(movedPath), File.Exists(movedPath + ".error") ? await File.ReadAllTextAsync(movedPath + ".error", TestContext.Current.CancellationToken) : "Driver exited without movement.");
            using var marker = JsonDocument.Parse(await File.ReadAllTextAsync(movedPath, TestContext.Current.CancellationToken));
            Assert.Equal(driver.Id, marker.RootElement.GetProperty("ProcessId").GetInt32());
            Assert.Equal(driverStart.Ticks, marker.RootElement.GetProperty("ProcessStartUtcTicks").GetInt64());
            driver.Refresh(); Assert.Equal(driverStart, driver.StartTime.ToUniversalTime());
            driver.Kill(); await driver.WaitForExitAsync(TestContext.Current.CancellationToken); // only directly launched exact owned manager PID
            Assert.False(fixture.Process.HasExited);
            // Windows can signal process termination before all file objects finish closing.
            AtomicFileRecoveryJournal? releasedJournal = null;
            var leaseWait = Stopwatch.StartNew();
            while (releasedJournal is null && leaseWait.Elapsed < TimeSpan.FromSeconds(3))
            {
                try { releasedJournal = new AtomicFileRecoveryJournal(journalPath); }
                catch (IOException) { await Task.Delay(25, TestContext.Current.CancellationToken); }
            }
            Assert.NotNull(releasedJournal);
            var journal = releasedJournal;
            var saved = (await journal.ReadAsync(TestContext.Current.CancellationToken)).Document!;
            Assert.Equal(2, saved.PendingEntries.Count);
            var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
            var store = new ComposerStateStore(new(new(saved.WorkspaceId, "Recovered fixture"), new CameraState(new(0, 0), 1), []));
            using var controller = new ComposerController(store);
            await using var engine = new WindowManagementEngine(controller, store, platform, journal);
            await engine.InitializeAsync(TestContext.Current.CancellationToken);
            Assert.Equal(ManagementState.RecoveryRequired, engine.Snapshot.State);
            Assert.All(await engine.RestoreAsync(false, TestContext.Current.CancellationToken), result => Assert.Equal(MotionOutcome.Blocked, result.Outcome));
            foreach (var entry in saved.PendingEntries)
            {
                Assert.Equal(Shift(entry.OriginalScreenBounds, -200, -80), platform.Observe(entry.Identity).Window!.ScreenBounds);
            }
            Assert.All(await engine.RestoreAsync(true, TestContext.Current.CancellationToken), result => Assert.Equal(MotionOutcome.Applied, result.Outcome));
            var catalog = new WindowsWindowCatalog();
            foreach (var entry in saved.PendingEntries)
                Assert.Equal(entry.OriginalScreenBounds, catalog.Inspect((nint)entry.Identity.HandleValue, new(Environment.ProcessId))!.Facts.Bounds);
            Assert.Empty((await journal.ReadAsync(TestContext.Current.CancellationToken)).Document!.PendingEntries);
        }
        finally { if (!driver.HasExited && driver.StartTime.ToUniversalTime() == driverStart) { driver.Kill(); await driver.WaitForExitAsync(TestContext.Current.CancellationToken); } }
    }

    private static PixelRect Shift(PixelRect rect, int x, int y) => new(rect.Left + x, rect.Top + y, rect.Right + x, rect.Bottom + y);
    private static RecoveryEntry Entry(CapturedWindow window) => new(Guid.NewGuid(), window.Identity, window.ScreenBounds, window.Placement, window.State);
    private static RecoveryDocument Document() => new(1, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, new CameraState(new(10, -20), 1),
        [new(Guid.NewGuid(), new(Guid.NewGuid(), 1234, 99, 123456, 1, @"C:\fixture.exe", "Fixture"), new(1, 2, 501, 402), new(0, 1, -1, -1, -1, -1, new(1, 2, 501, 402)), SavedWindowState.Normal)]);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    internal sealed class Server : IAsyncDisposable
    {
        internal required Process Process { get; init; }
        internal required DateTime StartTime { get; init; }
        internal required string Directory { get; init; }
        internal required string ReadyFile { get; init; }
        internal required WindowSelection[] Selections { get; init; }
        internal bool TransitionsDisabled { get; init; }
        internal int[] TransitionHResults { get; init; } = [];
        internal static string Executable
        {
            get
            {
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "InfiniteDesktopComposer.sln"))) directory = directory.Parent;
                return Path.Combine(directory!.FullName, "tools", "WindowProbes", "bin", "Release", "net8.0-windows", "WindowProbes.exe");
            }
        }
        internal static Process Launch(params string[] args)
        {
            var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            return Process.Start(start)!;
        }
        internal static async Task<Server> Start(bool disableTransitions = false)
        {
            var token = Guid.NewGuid().ToString("N");
            var directory = Path.Combine(Path.GetTempPath(), "IDC-native-" + token);
            System.IO.Directory.CreateDirectory(directory);
            var readyFile = Path.Combine(directory, "ready.json");
            var arguments = new List<string> { "--fixture-server", "--ready-file", readyFile, "--token", token };
            if (disableTransitions) arguments.Add("--no-transitions");
            var process = Launch(arguments.ToArray());
            var start = process.StartTime.ToUniversalTime();
            try
            {
                await Until(() => File.Exists(readyFile) || process.HasExited);
                using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(readyFile, TestContext.Current.CancellationToken));
                Assert.Equal(process.Id, ready.RootElement.GetProperty("ProcessId").GetInt32());
                Assert.Equal(start.Ticks, ready.RootElement.GetProperty("ProcessStartUtcTicks").GetInt64());
                Assert.Equal(token, ready.RootElement.GetProperty("Token").GetString());
                var transitionsDisabled = ready.RootElement.GetProperty("TransitionsDisabled").GetBoolean();
                Assert.Equal(disableTransitions, transitionsDisabled);
                var transitionResults = disableTransitions ? ready.RootElement.GetProperty("Windows").EnumerateArray()
                    .Select(w => w.GetProperty("DwmTransitionHResult").GetInt32()).ToArray() : [];
                if (disableTransitions) { Assert.NotEmpty(transitionResults); Assert.All(transitionResults, result => Assert.Equal(0, result)); }
                var selections = ready.RootElement.GetProperty("Windows").EnumerateArray().Select(w => new WindowSelection(w.GetProperty("Handle").GetInt64(), process.Id, Executable, w.GetProperty("ClassName").GetString()!)).ToArray();
                return new() { Process = process, StartTime = start, Directory = directory, ReadyFile = readyFile, Selections = selections,
                    TransitionsDisabled = transitionsDisabled, TransitionHResults = transitionResults };
            }
            catch { if (!process.HasExited && process.StartTime.ToUniversalTime() == start) process.Kill(); process.Dispose(); throw; }
        }
        internal static async Task Until(Func<bool> condition)
        { var watch = Stopwatch.StartNew(); while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(15)) await Task.Delay(50); Assert.True(condition(), "Owned fixture timed out."); }
        internal static async Task UntilBoundsSettle(Func<PixelRect?> read)
        {
            var deadline = Stopwatch.StartNew(); var unchanged = Stopwatch.StartNew();
            PixelRect? previous = null;
            while (deadline.Elapsed < TimeSpan.FromSeconds(15))
            {
                var current = read();
                if (current is null || current != previous) { previous = current; unchanged.Restart(); }
                else if (unchanged.Elapsed >= TimeSpan.FromMilliseconds(300)) return;
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }
            Assert.Fail("Owned restore bounds did not settle before the external-drag precondition.");
        }
        public async ValueTask DisposeAsync()
        {
            if (!Process.HasExited && Process.StartTime.ToUniversalTime() == StartTime)
            {
                PostMessageW((nint)Selections[0].HandleValue, 0x10, 0, 0);
                var completed = await Task.WhenAny(Process.WaitForExitAsync(), Task.Delay(3000));
                if (!Process.HasExited && Process.StartTime.ToUniversalTime() == StartTime) { Process.Kill(); await Process.WaitForExitAsync(); }
            }
            Process.Dispose();
            System.IO.Directory.Delete(Directory, true);
        }
    }
}
