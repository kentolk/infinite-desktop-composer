using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Sessions;

public sealed partial class WorkspaceCoordinator
{
    private bool RestorationAvailable => !engine.IsRecoveryPending && engine.Snapshot.State is ManagementState.Ready or ManagementState.Managing && controller.Snapshot.Mode != ComposerMode.Recovery;
    public Task<WorkspaceRestoreResult?> RestoreLastActiveAsync(CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized();
        if (!Settings.AutoRestoreLastActive || !RestorationAvailable) return null;
        var last = await persistence.GetLastActiveAsync(cancellationToken).ConfigureAwait(false);
        if (last is null) return null;
        return await RestoreDefinitionAsync(await persistence.LoadDefinitionAsync(last.Workspace, cancellationToken).ConfigureAwait(false), Settings.LaunchPolicy, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);
    public Task<WorkspaceRestoreResult> RestoreWorkspaceAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized(); return await RestoreDefinitionAsync(await persistence.LoadDefinitionAsync(workspace, cancellationToken).ConfigureAwait(false), Settings.LaunchPolicy, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);
    public Task<WorkspaceRestoreResult> RestoreLayoutAsync(Guid layoutId, CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized(); var layout = await persistence.GetLayoutAsync(layoutId, cancellationToken).ConfigureAwait(false) ?? throw new KeyNotFoundException("Saved layout does not exist.");
        return await RestoreDefinitionAsync(layout.Definition, Settings.LaunchPolicy, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);
    public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceSession session, LaunchPolicy launchPolicy, CancellationToken cancellationToken) => Serialized(async () =>
    {
        RequireInitialized(); ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(launchPolicy);
        var pins = ActiveDefinition?.Session.Workspace.Id == session.Workspace.Id ? ActiveDefinition.MonitorPins.Where(pin => session.Windows.Any(window => window.Id == pin.WindowId)) : [];
        return await RestoreDefinitionAsync(new(session, pins), launchPolicy, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    private async Task<WorkspaceRestoreResult> RestoreDefinitionAsync(WorkspaceDefinition wanted, LaunchPolicy policy, CancellationToken cancellationToken)
    {
        if (!RestorationAvailable) return FailedRestore(wanted, "Resolve Recovery before restoring a workspace.");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        lock (pendingGate) restoring = cancel;
        IsRestoring = true; LastError = null; LastRestoreResult = null; Interlocked.Increment(ref suppressSnapshots); Publish();
        var results = new Dictionary<Guid, WindowRestoreResult>(); var switched = false;
        var launchClaims = new HashSet<string>(StringComparer.Ordinal);
        var ordered = wanted.Session.Windows.OrderByDescending(window => window.MatchRule.Priority).ThenBy(window => window.Id).ToArray();
        long revision = -1;
        void Superseded(object? sender, ComposerSnapshot snapshot)
        {
            if (revision >= 0 && (snapshot.InputRevision != revision || snapshot.Mode != ComposerMode.Normal || snapshot.Session.Workspace.Id != wanted.Session.Workspace.Id))
                try { cancel.Cancel(); } catch (ObjectDisposedException) { }
        }
        store.Changed += Superseded;
        try
        {
            await SaveIntentAsync(cancel.Token).ConfigureAwait(false);
            var change = await engine.SwitchWorkspaceAsync(wanted.Session, cancel.Token).ConfigureAwait(false);
            if (!change.Applied) return FailedRestore(wanted, change.RejectionReason ?? "Workspace switch was blocked.");
            switched = true; revision = controller.Snapshot.InputRevision; boundRuntime.Clear();
            // Persist intent before any restored HWND is enrolled or moved.
            await persistence.SaveDefinitionAsync(wanted, true, cancel.Token).ConfigureAwait(false); ActiveDefinition = wanted;
            CaptureIntent(controller.Snapshot, engine.Snapshot);
            var inventory = await runtime.ReadAsync(cancel.Token).ConfigureAwait(false);
            var byRuntime = IndexByRuntime(inventory);
            var initial = EvaluateAll(ordered, inventory);
            foreach (var window in ordered)
            {
                if (initial.Errors.TryGetValue(window.Id, out var error)) results[window.Id] = FailedWindow(window.Id, error);
                else if (initial.Matches[window.Id].Status == WindowMatchStatus.Ambiguous || initial.DuplicateClaims.Contains(window.Id))
                    results[window.Id] = new(window.Id, RestoreWindowStatus.Ambiguous, detail: "Multiple candidates or saved definitions claim the same runtime window.");
            }
            foreach (var window in ordered)
            {
                if (results.ContainsKey(window.Id)) continue;
                if (cancel.IsCancellationRequested) { results[window.Id] = FailedWindow(window.Id, "Restoration was cancelled or superseded."); continue; }
                try
                {
                    // A discovery token is not lasting authority: rematch immediately before each enrollment.
                    inventory = await runtime.ReadAsync(cancel.Token).ConfigureAwait(false);
                    byRuntime = IndexByRuntime(inventory);
                    var fresh = EvaluateAll(ordered, inventory);
                    if (fresh.Errors.TryGetValue(window.Id, out var error)) { results[window.Id] = FailedWindow(window.Id, error); continue; }
                    var match = fresh.Matches[window.Id];
                    if (match.Status == WindowMatchStatus.Ambiguous || fresh.DuplicateClaims.Contains(window.Id))
                    { results[window.Id] = new(window.Id, RestoreWindowStatus.Ambiguous); continue; }
                    LaunchResult? launched = null; Exception? launchError = null;
                    if (match.Status == WindowMatchStatus.NotFound)
                    {
                        if (!policy.AllowsAttempt(window, 0)) { results[window.Id] = new(window.Id, RestoreWindowStatus.LaunchDenied); continue; }
                        var claim = LaunchClaimKey(window);
                        if (!launchClaims.Add(claim))
                        { results[window.Id] = FailedWindow(window.Id, "An equivalent launch remains unresolved in this restore; no second process was started."); continue; }
                        try { launched = await launcher.LaunchAsync(window, policy, cancel.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception failure) when (failure is not OutOfMemoryException) { launchError = failure; }
                        if (launched is { Status: LaunchStatus.Denied, Attempts: 0 } && launchError is null) launchClaims.Remove(claim);
                        inventory = await runtime.ReadAsync(cancel.Token).ConfigureAwait(false);
                        byRuntime = IndexByRuntime(inventory);
                        fresh = EvaluateAll(ordered, inventory);
                        if (fresh.Errors.TryGetValue(window.Id, out error)) { results[window.Id] = FailedWindow(window.Id, error); continue; }
                        match = fresh.Matches[window.Id];
                        if (match.Status == WindowMatchStatus.Ambiguous || fresh.DuplicateClaims.Contains(window.Id))
                        { results[window.Id] = new(window.Id, RestoreWindowStatus.Ambiguous); continue; }
                    }
                    if (match.Status == WindowMatchStatus.NotFound)
                    {
                        results[window.Id] = new(window.Id, launched?.Status switch
                        { LaunchStatus.Denied => RestoreWindowStatus.LaunchDenied, LaunchStatus.TimedOut => RestoreWindowStatus.TimedOut, _ => RestoreWindowStatus.LaunchFailed },
                            detail: Nonempty(launchError?.Message ?? launched?.Detail, "No unique window appeared after launch."));
                        continue;
                    }
                    if (match.UniqueWindowId is not { } uniqueId || !byRuntime.TryGetValue(uniqueId, out var candidate))
                    { results[window.Id] = new(window.Id, RestoreWindowStatus.NotFound, detail: "Matched runtime window disappeared before enrollment."); continue; }
                    results[window.Id] = await EnrollSavedAsync(window, candidate, wanted.MonitorPins.SingleOrDefault(pin => pin.WindowId == window.Id), revision, cancel.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { results[window.Id] = FailedWindow(window.Id, "Restoration was cancelled or superseded."); }
                catch (Exception error) when (error is not OutOfMemoryException) { results[window.Id] = FailedWindow(window.Id, Nonempty(error.Message, "Restoration failed.")); }
            }
            CaptureIntentIfCurrent(); await SaveIntentAsync(CancellationToken.None).ConfigureAwait(false);
            LastRestoreResult = new(wanted.Session.Workspace, true, wanted.Session.Windows.Select(window => results[window.Id])); Publish(); return LastRestoreResult;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LastError = Nonempty(error.Message, "Restoration failed.");
            foreach (var window in ordered) results.TryAdd(window.Id, FailedWindow(window.Id, LastError));
            LastRestoreResult = new(wanted.Session.Workspace, switched, wanted.Session.Windows.Select(window => results[window.Id])); Publish(); return LastRestoreResult;
        }
        finally
        {
            store.Changed -= Superseded;
            lock (pendingGate) { if (ReferenceEquals(restoring, cancel)) restoring = null; }
            IsRestoring = false; Interlocked.Decrement(ref suppressSnapshots);
            CaptureIntentIfCurrent(); lock (pendingGate) if (initialized && generation > savedGeneration) QueueAutosaveLocked(); Publish();
        }
    }
    private static Dictionary<Guid, RuntimeWindow> IndexByRuntime(IReadOnlyList<RuntimeWindow> inventory)
    {
        var index = new Dictionary<Guid, RuntimeWindow>(inventory.Count);
        foreach (var window in inventory) index[window.RuntimeId] = window;
        return index;
    }
    private sealed record MatchBatch(Dictionary<Guid, WindowMatchResult> Matches, Dictionary<Guid, string> Errors, HashSet<Guid> DuplicateClaims);
    private MatchBatch EvaluateAll(IReadOnlyList<WindowPlacement> windows, IReadOnlyList<RuntimeWindow> inventory)
    {
        var matches = new Dictionary<Guid, WindowMatchResult>(); var errors = new Dictionary<Guid, string>();
        var snapshot = inventory.ToArray();
        foreach (var window in windows)
            try { matches[window.Id] = matcher.Match(window.MatchRule, snapshot); }
            catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException) { errors[window.Id] = Nonempty(error.Message, "Matching was inconclusive."); }
        var duplicates = matches.Where(pair => pair.Value.Status == WindowMatchStatus.Unique).GroupBy(pair => pair.Value.UniqueWindowId)
            .Where(group => group.Count() > 1).SelectMany(group => group.Select(pair => pair.Key)).ToHashSet();
        return new(matches, errors, duplicates);
    }
    private async Task<WindowRestoreResult> EnrollSavedAsync(WindowPlacement saved, RuntimeWindow candidate, SavedMonitorPin? pin, long revision, CancellationToken cancellationToken)
    {
        var currentIds = engine.Snapshot.ManagedWindowIds.ToHashSet();
        foreach (var stale in boundRuntime.Keys.Where(id => !currentIds.Contains(id)).ToArray()) boundRuntime.Remove(stale);
        if (boundRuntime.Any(pair => pair.Key != saved.Id && pair.Value == candidate.RuntimeId)) return new(saved.Id, RestoreWindowStatus.Ambiguous, detail: "Runtime window is already assigned.");
        if (candidate.ExecutablePath is null || candidate.WindowClass is null) return FailedWindow(saved.Id, "Runtime enrollment metadata is incomplete.");
        var result = await engine.RestoreSavedWindowAsync(saved, new(candidate.Handle.ToInt64(), candidate.ProcessId, candidate.ExecutablePath, candidate.WindowClass), revision, pin, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == MotionOutcome.Applied) { boundRuntime[saved.Id] = candidate.RuntimeId; return new(saved.Id, RestoreWindowStatus.Restored, candidate.RuntimeId); }
        return new(saved.Id, result.Outcome switch { MotionOutcome.Ambiguous => RestoreWindowStatus.Ambiguous, MotionOutcome.NotFound => RestoreWindowStatus.NotFound, _ => RestoreWindowStatus.Failed }, detail: Nonempty(result.Message, result.Outcome.ToString()));
    }
    private WorkspaceRestoreResult FailedRestore(WorkspaceDefinition definition, string detail)
    {
        LastError = detail; LastRestoreResult = new(definition.Session.Workspace, false, definition.Session.Windows.Select(window => FailedWindow(window.Id, detail))); Publish(); return LastRestoreResult;
    }
    private static WindowRestoreResult FailedWindow(Guid id, string detail) => new(id, RestoreWindowStatus.Failed, detail: Nonempty(detail, "Operation failed."));
    private static string Nonempty(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
    private static string LaunchClaimKey(WindowPlacement window)
    {
        static string? Canonical(string? value) => value?.Replace('/', '\\').ToUpperInvariant();
        var rule = window.MatchRule; var profile = window.LaunchProfile!;
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            Process = rule.ProcessName.ToUpperInvariant(), Path = Canonical(rule.ExecutablePath), Class = rule.WindowClass?.ToUpperInvariant(),
            rule.TitlePattern, rule.AdditionalIdentity, Executable = Canonical(profile.ExecutablePath),
            Directory = Canonical(profile.WorkingDirectory ?? Path.GetDirectoryName(profile.ExecutablePath)), profile.Arguments
        });
    }
}
