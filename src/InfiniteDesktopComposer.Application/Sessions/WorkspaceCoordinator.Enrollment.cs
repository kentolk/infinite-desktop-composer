using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Placement;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Sessions;

public sealed partial class WorkspaceCoordinator
{
    public Task<WindowRestoreResult> ResolveWindowAsync(Guid savedWindowId, Guid runtimeId, CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized();
        if (!RestorationAvailable || controller.Snapshot.Mode != ComposerMode.Normal)
            return FailedWindow(savedWindowId, "Finish Overview or Recovery before resolving a saved window.");
        await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
        var definition = ActiveDefinition!;
        var saved = definition.Session.Windows.SingleOrDefault(window => window.Id == savedWindowId);
        if (saved is null) return FailedWindow(savedWindowId, "Saved window does not exist.");
        try
        {
            var revision = controller.Snapshot.InputRevision;
            var inventory = await runtime.ReadAsync(cancellationToken).ConfigureAwait(false);
            var match = matcher.Match(saved.MatchRule, inventory.ToArray());
            var selected = inventory.SingleOrDefault(window => window.RuntimeId == runtimeId);
            if (selected is null || !match.CandidateWindowIds.Contains(runtimeId)) return FailedWindow(savedWindowId, "Select a current candidate belonging to this rule.");
            if (!EnsureSavedPresent(saved, revision)) return FailedWindow(savedWindowId, "Resolution was superseded by newer input.");
            var result = await EnrollSavedAsync(saved, selected, definition.MonitorPins.SingleOrDefault(pin => pin.WindowId == saved.Id), revision, cancellationToken).ConfigureAwait(false);
            await engine.DrainAsync(cancellationToken).ConfigureAwait(false);
            CaptureIntentIfCurrent(); await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
            var outcomes = (LastRestoreResult?.Windows ?? []).Where(window => window.WindowId != savedWindowId).Append(result);
            LastRestoreResult = new(definition.Session.Workspace, true, outcomes); Publish(); return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        { return FailedWindow(savedWindowId, Nonempty(error.Message, "Explicit resolution failed.")); }
    }, cancellationToken);

    public Task<IReadOnlyList<MotionResult>> ManageNewAsync(IReadOnlyList<WindowSelection> selections, VirtualRect? userRule = null,
        CancellationToken cancellationToken = default) => Serialized<IReadOnlyList<MotionResult>>(async () =>
    {
        RequireInitialized(); ArgumentNullException.ThrowIfNull(selections);
        var selectedCopy = selections.ToArray();
        if (!RestorationAvailable || controller.Snapshot.Mode != ComposerMode.Normal) return [new(Guid.Empty, MotionOutcome.Blocked, "Management is blocked.")];
        await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref suppressSnapshots);
        try
        {
            var active = ActiveDefinition!;
            if (controller.Snapshot.Session.Workspace.Id != active.Session.Workspace.Id)
            {
                var switched = await engine.SwitchWorkspaceAsync(active.Session, cancellationToken).ConfigureAwait(false);
                if (!switched.Applied) return [new(Guid.Empty, MotionOutcome.Blocked, switched.RejectionReason)];
                boundRuntime.Clear();
            }
            var revision = controller.Snapshot.InputRevision;
            var inventory = await runtime.ReadAsync(cancellationToken).ConfigureAwait(false);
            var managed = engine.Snapshot.ManagedWindowIds.ToHashSet();
            var unresolved = active.Session.Windows.Where(window => !managed.Contains(window.Id)).ToArray();
            var matching = EvaluateAll(unresolved, inventory);
            var results = new List<MotionResult>();
            foreach (var selection in selectedCopy)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (selection is null) { results.Add(new(Guid.Empty, MotionOutcome.Ineligible)); continue; }
                if (controller.Snapshot.InputRevision != revision || controller.Snapshot.Mode != ComposerMode.Normal)
                { results.Add(new(Guid.Empty, MotionOutcome.Cancelled)); continue; }
                var selected = inventory.SingleOrDefault(window => window.Handle.ToInt64() == selection.HandleValue && window.ProcessId == selection.ProcessId &&
                    StringComparer.OrdinalIgnoreCase.Equals(window.ExecutablePath, selection.ExecutablePath) && StringComparer.Ordinal.Equals(window.WindowClass, selection.ClassName));
                if (selected is null) { results.Add(new(Guid.Empty, MotionOutcome.NotFound, "Refresh the selected window before enrollment.")); continue; }
                var alreadyBound = boundRuntime.FirstOrDefault(pair => pair.Value == selected.RuntimeId && engine.Snapshot.ManagedWindowIds.Contains(pair.Key));
                if (alreadyBound.Key != Guid.Empty) { results.Add(new(alreadyBound.Key, MotionOutcome.Applied, "Window is already managed.")); continue; }
                if (matching.Errors.Count > 0)
                { results.Add(new(Guid.Empty, MotionOutcome.Ineligible, "Saved identity could not be determined: " + string.Join("; ", matching.Errors.Values))); continue; }
                var savedMatches = unresolved.Where(window => matching.Matches[window.Id].CandidateWindowIds.Contains(selected.RuntimeId)).ToArray();
                if (savedMatches.Length > 1 || savedMatches.Any(window => matching.Matches[window.Id].Status == WindowMatchStatus.Ambiguous || matching.DuplicateClaims.Contains(window.Id)))
                { results.Add(new(Guid.Empty, MotionOutcome.Ambiguous, "Resolve the saved window explicitly in Workspaces.")); continue; }
                if (savedMatches.Length == 1)
                {
                    var saved = savedMatches[0];
                    if (!EnsureSavedPresent(saved, revision)) { results.Add(new(saved.Id, MotionOutcome.Cancelled)); continue; }
                    var restored = await EnrollSavedAsync(saved, selected, active.MonitorPins.SingleOrDefault(pin => pin.WindowId == saved.Id), revision, cancellationToken).ConfigureAwait(false);
                    results.Add(new(saved.Id, restored.Status == RestoreWindowStatus.Restored ? MotionOutcome.Applied : restored.Status == RestoreWindowStatus.Ambiguous ? MotionOutcome.Ambiguous : MotionOutcome.NativeFailure, restored.Detail));
                    continue;
                }
                var enrolled = await engine.ManageAsync([selection], cancellationToken).ConfigureAwait(false);
                foreach (var admitted in enrolled)
                {
                    if (admitted.Outcome == MotionOutcome.NonNormal)
                    {
                        var normalized = await engine.NormalizeNewSavedBoundsAsync(admitted.WindowId, cancellationToken).ConfigureAwait(false);
                        results.Add(admitted with { Message = normalized.Message }); continue;
                    }
                    if (admitted.Outcome != MotionOutcome.Applied) { results.Add(admitted); continue; }
                    while (true)
                    {
                        var live = controller.Snapshot;
                        if (live.InputRevision != revision || live.Mode != ComposerMode.Normal)
                        { results.Add(admitted with { Outcome = MotionOutcome.Cancelled }); break; }
                        var added = live.Session.Windows.SingleOrDefault(window => window.Id == admitted.WindowId);
                        if (added is null) { results.Add(admitted with { Outcome = MotionOutcome.NotFound }); break; }
                        var occupied = new WorkspaceSession(live.Session.Workspace, live.Session.Camera, live.Session.Windows.Where(window => window.Id != added.Id));
                        var proposal = PlacementResolver.Resolve(occupied, added.Bounds.Size, topology(), userRule: userRule);
                        if (proposal is null) { results.Add(admitted with { Outcome = MotionOutcome.Unrepresentable, Message = "No safe placement proposal." }); break; }
                        if (!controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id,
                            live.Session.Windows.Select(window => window.Id == added.Id ? added.Move(proposal.Bounds) : window).ToArray())).Applied) continue;
                        await engine.DrainAsync(cancellationToken).ConfigureAwait(false);
                        var native = engine.Snapshot.Results.LastOrDefault(result => result.WindowId == added.Id);
                        results.Add(native ?? admitted); boundRuntime[added.Id] = selected.RuntimeId; break;
                    }
                }
            }
            await engine.DrainAsync(cancellationToken).ConfigureAwait(false);
            CaptureIntentIfCurrent(); await SaveIntentAsync(cancellationToken).ConfigureAwait(false); Publish(); return results.AsReadOnly();
        }
        finally
        {
            Interlocked.Decrement(ref suppressSnapshots);
            CaptureIntentIfCurrent(); lock (pendingGate) if (generation > savedGeneration) QueueAutosaveLocked();
        }
    }, cancellationToken);

    private bool EnsureSavedPresent(WindowPlacement saved, long revision)
    {
        while (true)
        {
            var live = controller.Snapshot;
            if (live.InputRevision != revision || live.Mode != ComposerMode.Normal || live.Session.Workspace.Id != saved.WorkspaceId) return false;
            if (live.Session.Windows.Any(window => window.Id == saved.Id)) return true;
            if (controller.Dispatch(new ReplaceManagedWindows(live.Version, saved.WorkspaceId, live.Session.Windows.Append(saved).ToArray())).Applied) return true;
        }
    }
}
