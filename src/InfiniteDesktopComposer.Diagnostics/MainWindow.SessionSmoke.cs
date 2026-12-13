using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private SessionSmokeEvidence? _sessionSmoke;

    private async Task RunSessionSmokeAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "IDC-sessions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var token = Guid.NewGuid().ToString("N");
        var legacyPath = Path.Combine(directory, "recovery-v1.json");
        var firstReadyPath = Path.Combine(directory, "first-ready.json");
        var launchReadyPath = Path.Combine(directory, "launched-ready.json");
        var workspaceImage = Path.Combine(Path.GetDirectoryName(_options.ScreenshotPath!)!, Path.GetFileNameWithoutExtension(_options.ScreenshotPath!) + "-sessions.png");
        Process? original = null, launched = null; long originalStart = 0, launchedStart = 0;
        var roundtrip = false; var manual = false; var allowedLaunch = false; var ambiguity = false;
        var partial = false; var legacyPreserved = false; var durable = false; var clean = false;
        byte[]? legacyBytes = null; string? error = null;
        var outcomes = new List<string>();
        try
        {
            if (_input.IsRunning) throw new InvalidOperationException("Session smoke must not install input hooks.");
            await using (var journal = new AtomicFileRecoveryJournal(legacyPath))
                await journal.WriteAsync(new(1, Guid.NewGuid(), _controller.Snapshot.Session.Workspace.Id, DateTimeOffset.UtcNow,
                    _controller.Snapshot.Session.Camera.Fallback, []), CancellationToken.None);
            legacyBytes = await File.ReadAllBytesAsync(legacyPath);
            var start = new ProcessStartInfo(_options.FixtureExecutable!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "--fixture-server", "--ready-file", firstReadyPath, "--token", token }) start.ArgumentList.Add(argument);
            original = Process.Start(start) ?? throw new InvalidOperationException("Fixture did not start.");
            originalStart = original.StartTime.ToUniversalTime().Ticks;
            var firstReady = await ReadSessionReadyAsync(firstReadyPath, token, original.Id, originalStart);
            await InitializeManagementAsync(legacyPath, useSqlite: true);
            if (_management is null || _sessions is null || _workspaceStorage is null) throw new InvalidOperationException("SQLite sessions did not initialize.");
            var enroll = await _sessions.ManageNewAsync(firstReady.Windows.Select(window => new WindowSelection(window.Handle,
                original.Id, _options.FixtureExecutable!, window.ClassName)).ToArray());
            if (enroll.Count != 2 || enroll.Any(result => result.Outcome != MotionOutcome.Applied)) throw new InvalidOperationException("Owned session enrollment failed.");
            var ids = enroll.Select(result => result.WindowId).ToArray();
            for (var index = 0; index < ids.Length; index++)
            {
                var window = _controller.Snapshot.Session.Windows.Single(window => window.Id == ids[index]);
                var rule = new WindowMatchRule(window.MatchRule.ProcessName, window.MatchRule.ExecutablePath, window.MatchRule.WindowClass,
                    "^" + Regex.Escape(firstReady.Windows[index].Title) + "$", index);
                await _sessions.ConfigureWindowAsync(window.Id, rule, true, new LaunchProfile(Guid.NewGuid(), _options.FixtureExecutable!,
                    ["--fixture-server", "--ready-file", launchReadyPath, "--token", token], Path.GetDirectoryName(_options.FixtureExecutable), true));
            }
            var live = _controller.Snapshot;
            var wanted = live.Session.Windows.Select(window => window.Move(new(window.Id == ids[0] ? new VirtualPoint(1000, 500) : new VirtualPoint(300, 200), window.Bounds.Size))).ToArray();
            if (!_controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id, wanted)).Applied) throw new InvalidOperationException("Owned layout setup was superseded.");
            await _management.DrainAsync(); await _sessions.SaveCurrentAsync();
            var preset = await _sessions.SaveLayoutAsync("Проверочная раскладка");
            var gesture = Guid.NewGuid(); _controller.Dispatch(new BeginPan(gesture, new(0, 0))); _controller.Dispatch(new EndPan(gesture, new(-50, 0)));
            await _management.DrainAsync(); await _sessions.SaveCurrentAsync();
            var restoredPreset = await _sessions.RestoreLayoutAsync(preset.Id);
            manual = restoredPreset.Windows.Count == 2 && restoredPreset.Windows.All(result => result.Status == RestoreWindowStatus.Restored)
                && _controller.Snapshot.Session.Camera == preset.Definition.Session.Camera;
            if (!manual) throw new InvalidOperationException("Manual layout restoration failed.");
            _startupSessionPending = true;
            var recoveryCycles = 0;
            void CountRecovery(object? _, ManagementSnapshot state) { if (state.State == ManagementState.Recovering) Interlocked.Increment(ref recoveryCycles); }
            _management.Changed += CountRecovery;
            await RestoreManagedAndResumeAsync(true);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var recoveryDrain = Stopwatch.StartNew();
            while (Volatile.Read(ref _recoveryScheduled) != 0 && recoveryDrain.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(20);
            _management.Changed -= CountRecovery;
            if (recoveryCycles != 2) // Explicit recovery and the coordinator's old-session release.
                throw new InvalidOperationException($"Confirmed Recovery queued duplicate native cleanup: {recoveryCycles} cycles.");
            if (_startupSessionPending || _management.Snapshot.ManagedWindowIds.Count != 2 || _controller.Snapshot.Mode != ComposerMode.Normal)
                throw new InvalidOperationException("Confirmed Recovery replayed after resuming the saved workspace.");
            outcomes.Add("confirmed-recovery:resumed-without-replay");
            var workspace = _sessions.ActiveDefinition!.Session.Workspace;
            await _sessions.FlushAsync();
            await CloseSessionsAsync(); await CloseManagementAsync(); _management = null; await CloseSessionStorageAsync();
            await InitializeManagementAsync(legacyPath, useSqlite: true);
            if (_management is null || _sessions is null || _workspaceStorage is null) throw new InvalidOperationException("Session restart failed.");
            var stored = await _workspaceStorage.LoadDefinitionAsync(workspace, CancellationToken.None);
            roundtrip = stored.Session.Windows.Count == 2 && stored.Session.Windows.All(window => window.LaunchProfile?.IsEnabled == true)
                && _sessions.LastRestoreResult?.Windows.All(result => result.Status == RestoreWindowStatus.Restored) == true
                && _management.Snapshot.ManagedWindowIds.Count == 2;
            if (!roundtrip) throw new InvalidOperationException("SQLite restart did not restore the last active saved workspace.");
            if (original.HasExited || original.StartTime.ToUniversalTime().Ticks != originalStart) throw new InvalidOperationException("Original fixture identity changed.");
            original.Kill(); await original.WaitForExitAsync();
            _management.NotifyLifecycleChanged(); await _management.DrainAsync();
            await _sessions.FlushAsync();
            var restoreMissing = await _sessions.RestoreWorkspaceAsync(workspace);
            outcomes.AddRange(restoreMissing.Windows.Select(result => "missing:" + result.Status + ":" + result.Detail));
            if (restoreMissing.Windows.Count != 2 || restoreMissing.Windows.Any(result => result.Status != RestoreWindowStatus.Restored))
                throw new InvalidOperationException("Missing fixture restore: " + string.Join("; ", outcomes));
            var launchedReady = await ReadSessionReadyAsync(launchReadyPath, token);
            launched = Process.GetProcessById(launchedReady.ProcessId); launchedStart = launched.StartTime.ToUniversalTime().Ticks;
            if (launchedStart != launchedReady.ProcessStartUtcTicks || !StringComparer.OrdinalIgnoreCase.Equals(launched.MainModule?.FileName, Path.GetFullPath(_options.FixtureExecutable!)))
                throw new InvalidOperationException("Launched fixture ownership could not be verified.");
            allowedLaunch = restoreMissing.Windows.Count == 2 && restoreMissing.Windows.All(result => result.Status == RestoreWindowStatus.Restored)
                && launchedStart != originalStart && _management.Snapshot.ManagedWindowIds.Count == 2;
            var recovery = await _workspaceStorage.RecoveryJournal.ReadAsync(CancellationToken.None);
            durable = recovery.Document?.PendingEntries.Count == 2 && recovery.Document.PendingEntries.All(entry =>
                launchedReady.Windows.Any(window => window.Bounds == entry.OriginalScreenBounds));
            if (!allowedLaunch || !durable) throw new InvalidOperationException("Allowed fixture launch or durable native before-images failed.");
            var firstSaved = _sessions.ActiveDefinition!.Session.Windows.Single(window => window.Id == ids[0]);
            await _sessions.ConfigureWindowAsync(firstSaved.Id, new(firstSaved.MatchRule.ProcessName, firstSaved.MatchRule.ExecutablePath, firstSaved.MatchRule.WindowClass), true, firstSaved.LaunchProfile);
            var ambiguous = await _sessions.RestoreWorkspaceAsync(workspace);
            ambiguity = ambiguous.Windows.Any(result => result.WindowId == ids[0] && result.Status == RestoreWindowStatus.Ambiguous)
                && !_management.Snapshot.ManagedWindowIds.Contains(ids[0]) && !launched.HasExited;
            outcomes.AddRange(ambiguous.Windows.Select(result => "ambiguity:" + result.Status));
            firstSaved = _sessions.ActiveDefinition!.Session.Windows.Single(window => window.Id == ids[0]);
            await _sessions.ConfigureWindowAsync(firstSaved.Id, new(firstSaved.MatchRule.ProcessName, firstSaved.MatchRule.ExecutablePath,
                firstSaved.MatchRule.WindowClass, "^absent-" + token + "$"), false, firstSaved.LaunchProfile);
            var partialResult = await _sessions.RestoreWorkspaceAsync(workspace);
            partial = partialResult.Windows.Any(result => result.Status == RestoreWindowStatus.Restored)
                && partialResult.Windows.Any(result => result.Status == RestoreWindowStatus.LaunchDenied);
            outcomes.AddRange(partialResult.Windows.Select(result => "partial:" + result.Status));
            if (!ambiguity || !partial) throw new InvalidOperationException("Ambiguous or partial restoration looked successful.");
            legacyPreserved = legacyBytes.SequenceEqual(await File.ReadAllBytesAsync(legacyPath));
            _workspaceWindow = new WorkspaceWindow(_sessions, redactTitles: true) { Owner = this };
            _workspaceWindow.Show(); await _workspaceWindow.RefreshViewAsync();
            _workspaceWindow.SelectSavedWindow(ids[0]);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            SaveOverviewVisual(_workspaceWindow, workspaceImage);
        }
        catch (Exception exception) { error = exception.GetType().Name + ": " + exception.Message; }
        finally
        {
            _workspaceWindow?.Close();
            await CloseSessionsAsync();
            if (_management is not null && _workspaceStorage is not null)
            {
                await _management.RestoreAsync(false);
                var read = await _workspaceStorage.RecoveryJournal.ReadAsync(CancellationToken.None);
                clean = read.Document?.PendingEntries.Count == 0;
            }
            await CloseManagementAsync(); _management = null; await CloseSessionStorageAsync();
            if (legacyBytes is not null) legacyPreserved &= legacyBytes.SequenceEqual(await File.ReadAllBytesAsync(legacyPath));
            foreach (var child in new[] { original, launched })
            {
                if (child is null) continue;
                var expected = ReferenceEquals(child, original) ? originalStart : launchedStart;
                try { if (!child.HasExited && expected > 0 && child.StartTime.ToUniversalTime().Ticks == expected) { child.Kill(); await child.WaitForExitAsync(); } }
                finally { child.Dispose(); }
            }
        }
        var passed = error is null && roundtrip && manual && allowedLaunch && ambiguity && partial && legacyPreserved && durable && clean && !_managementCleanupFailed;
        _sessionSmoke = new(passed, roundtrip, manual, allowedLaunch, ambiguity, partial, legacyPreserved, durable, clean, workspaceImage, outcomes, error);
        ManagementStatusText.Text = passed ? "Session smoke: PASS · SQLite, раскладки, запуск, неоднозначность и Recovery" : "Session smoke: FAIL · " + error;
    }

    private static async Task<FixtureReady> ReadSessionReadyAsync(string path, string token, int? processId = null, long? startTicks = null)
    {
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException("Owned fixture did not publish readiness.");
            await Task.Delay(40);
        }
        var ready = JsonSerializer.Deserialize<FixtureReady>(await File.ReadAllTextAsync(path)) ?? throw new InvalidDataException("Missing fixture metadata.");
        if (ready.Token != token || ready.Windows.Length != 2 || ready.Windows.Select(window => window.Handle).Distinct().Count() != 2 ||
            processId is { } pid && ready.ProcessId != pid || startTicks is { } ticks && ready.ProcessStartUtcTicks != ticks ||
            ready.Windows.Any(window => window.ClassName != "IDC.Phase5.Fixture." + token || !window.Title.EndsWith(token, StringComparison.Ordinal)))
            throw new InvalidDataException("Owned fixture metadata mismatch.");
        return ready;
    }
}

internal sealed record SessionSmokeEvidence(bool Passed, bool SavedRoundTrip, bool ManualLayoutRestored, bool AllowedMissingLaunch,
    bool AmbiguityBlocked, bool PartialFailureReported, bool LegacyBytesPreserved, bool RecoveryDurable, bool CleanShutdown,
    string WorkspaceScreenshotPath, IReadOnlyList<string> Outcomes, string? Error)
{
    public bool ArbitraryUserWindowsMoved => false;
}
