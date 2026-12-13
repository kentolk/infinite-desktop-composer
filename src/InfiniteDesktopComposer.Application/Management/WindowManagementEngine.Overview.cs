using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

public sealed partial class WindowManagementEngine
{
    private sealed record OverviewBaseline(Guid DraftId, Guid WorkspaceId, long Epoch, IReadOnlyDictionary<Guid, CaptureResult> Windows);
    private OverviewBaseline? overviewBaseline;

    public async Task<OverviewOpenResult> BeginOverviewAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref recovery) != 0) return new(false, null, [], "Recovery blocks Overview.");
        var requested = controller.Dispatch(new CancelInput(InputCancelReason.NewOperation));
        var revision = requested.Snapshot.InputRevision;
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var live = controller.Snapshot;
                if (!CanManage(live) || live.InputRevision != revision)
                    return new(false, null, [], "Overview was blocked or superseded by newer input.");
                var captures = new Dictionary<Guid, CaptureResult>();
                var windows = live.Session.Windows.ToArray();
                var external = new Dictionary<Guid, Observation>();
                var topology = platform.ReadTopology();
                for (var index = 0; index < windows.Length; index++)
                {
                    var placement = windows[index];
                    if (!bindings.TryGetValue(placement.Id, out var identity)) continue;
                    var captured = platform.Observe(identity);
                    captures[placement.Id] = captured;
                    if (captured.Window is not { } actual || captured.Outcome != MotionOutcome.Applied) continue;
                    observations.TryGetValue(placement.Id, out var previous);
                    if (actual.State != SavedWindowState.Normal) { windows[index] = placement.WithState(actual.State); continue; }
                    if (previous is { State: SavedWindowState.Normal } && previous.Bounds == actual.ScreenBounds) continue;
                    var anchor = previous is { HasNormal: true } ? previous.Camera : CameraFor(live.Session.Camera, HostKeyOf(actual.ScreenBounds, topology));
                    if (!TryRebase(placement, actual, anchor, out var rebased)) continue;
                    if (placement.PinState is { } pin)
                    {
                        MonitorPinGeometry.TryCapture(actual.ScreenBounds, topology, out var actualMonitor);
                        rebased = rebased!.Pin(new(new(actual.ScreenBounds.Left, actual.ScreenBounds.Top), actualMonitor?.MonitorId ?? pin.MonitorId));
                    }
                    windows[index] = rebased!;
                    external[placement.Id] = new(actual.ScreenBounds, anchor, actual.State, true);
                }
                if (!CanManage(controller.Snapshot) || controller.Snapshot.InputRevision != revision)
                    return new(false, null, [], "Overview was superseded during observation.");
                if (!windows.SequenceEqual(live.Session.Windows))
                {
                    if (!controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id, windows)).Applied) continue;
                    foreach (var pair in external)
                    {
                        observations[pair.Key] = pair.Value;
                        var updated = windows.Single(w => w.Id == pair.Key);
                        if (updated.PinState is not null && !MonitorPinGeometry.TryCapture(pair.Value.Bounds, topology, out _))
                        { monitorPins.Remove(pair.Key); monitorRecapture.Add(pair.Key); }
                        else UpdateMonitorAnchor(updated, pair.Value.Bounds, topology);
                    }
                    live = controller.Snapshot;
                }
                if (live.InputRevision != revision) return new(false, null, [], "Newer input superseded Overview.");
                var entered = controller.Dispatch(new EnterOverview(live.Version, revision));
                if (!entered.Applied || entered.Snapshot.Draft is not { } draft)
                    return new(false, null, [], entered.RejectionReason);
                overviewBaseline = new(draft.Id, live.Session.Workspace.Id, Volatile.Read(ref epoch), captures);
                if (!OverviewActive(draft.Id, overviewBaseline))
                {
                    overviewBaseline = null;
                    return new(false, null, [], "Overview was superseded during publication.");
                }
                var sources = bindings.Select(pair => new OverviewWindowSource(pair.Key, pair.Value,
                    captures.TryGetValue(pair.Key, out var observed) ? observed.Window?.State != SavedWindowState.Normal && observed.Outcome == MotionOutcome.Applied
                        ? MotionOutcome.NonNormal : observed.Outcome : MotionOutcome.NotFound)).ToArray();
                return new(true, draft.Id, Array.AsReadOnly(sources));
            }
        }
        finally { mutation.Release(); }
    }

    public async Task<IReadOnlyList<MotionResult>> ApplyOverviewAsync(Guid draftId, CancellationToken cancellationToken = default)
    {
        var before = controller.Snapshot;
        if (Volatile.Read(ref recovery) != 0 || before.Mode != ComposerMode.Overview || before.Draft?.Id != draftId ||
            !controller.Dispatch(new BeginOverviewApply(draftId, before.Version)).Applied)
            return [new(Guid.Empty, MotionOutcome.Blocked, "Overview apply is stale or blocked.")];
        var operationToken = controller.OperationToken;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(operationToken, cancellationToken);
        try { await mutation.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (controller.Snapshot.Draft?.Id == draftId) controller.Dispatch(new CancelInput(InputCancelReason.User));
            throw;
        }
        try
        {
            var live = controller.Snapshot;
            var baseline = overviewBaseline;
            if (!OverviewActive(draftId, baseline) || linked.IsCancellationRequested)
                return [new(Guid.Empty, MotionOutcome.Cancelled, "Overview was superseded.")];
            var draft = live.Draft!;
            var windows = live.Session.Windows.ToDictionary(w => w.Id);
            var results = new Dictionary<Guid, MotionResult>();
            var moves = new List<NativeMove>();
            var desired = new Dictionary<Guid, WindowPlacement>();
            var parkedTargets = new HashSet<Guid>();
            var acknowledged = new Dictionary<Guid, Observation>();
            var topology = platform.ReadTopology();
            foreach (var edited in draft.Layout.Windows)
            {
                var source = draft.Source.Windows.Single(w => w.Id == edited.Id);
                if (source.Bounds == edited.Bounds) continue;
                if (source.PinState is not null || source.State != SavedWindowState.Normal)
                { results[edited.Id] = new(edited.Id, MotionOutcome.Blocked, "Card is read-only."); continue; }
                if (!bindings.TryGetValue(edited.Id, out var identity) || !baseline!.Windows.TryGetValue(edited.Id, out var original))
                { results[edited.Id] = new(edited.Id, MotionOutcome.NotFound); continue; }
                var fresh = platform.Observe(identity);
                if (fresh.Outcome != MotionOutcome.Applied || fresh.Window is not { } actual)
                { results[edited.Id] = new(edited.Id, fresh.Outcome, fresh.Message, fresh.NativeError); continue; }
                if (actual.State != SavedWindowState.Normal)
                {
                    windows[edited.Id] = source.WithState(actual.State);
                    results[edited.Id] = new(edited.Id, MotionOutcome.NonNormal, "Window state changed during Overview."); continue;
                }
                var hostCamera = CameraFor(live.Session.Camera, HostKeyOf(actual.ScreenBounds, topology));
                if (original.Outcome != MotionOutcome.Applied || original.Window is not { State: SavedWindowState.Normal } prior || prior.Identity != actual.Identity || prior.ScreenBounds != actual.ScreenBounds)
                {
                    ReconcileOverviewActual(source, actual, hostCamera, windows, acknowledged);
                    results[edited.Id] = new(edited.Id, MotionOutcome.Conflict, "Window changed outside Overview; draft geometry was not applied."); continue;
                }
                var projection = WindowProjector.Project(edited, hostCamera, topology);
                if (projection.Status == WindowProjectionStatus.NoMonitors)
                { results[edited.Id] = new(edited.Id, MotionOutcome.NoMonitors); continue; }
                if (projection.Bounds is not { } bounds)
                { results[edited.Id] = new(edited.Id, MotionOutcome.Unrepresentable); continue; }
                var target = projection.NativeBounds;
                if (target is null || !Bounded(target.Value))
                {
                    parkedTargets.Add(edited.Id);
                    var width = Math.Round(bounds.Size.Width, MidpointRounding.AwayFromZero);
                    var height = Math.Round(bounds.Size.Height, MidpointRounding.AwayFromZero);
                    target = width is >= 1 and <= 60000 && height is >= 1 and <= 60000
                        ? Parking(new(0, 0, (int)width, (int)height), topology) : null;
                }
                if (target is null) { results[edited.Id] = new(edited.Id, MotionOutcome.NoParkingSlot); continue; }
                moves.Add(new(edited.Id, identity, target.Value, actual.ScreenBounds));
                desired[edited.Id] = edited;
            }
            if (!OverviewActive(draftId, baseline) || linked.IsCancellationRequested)
                return [new(Guid.Empty, MotionOutcome.Cancelled, "Overview was cancelled before native admission.")];
            if (moves.Count > 0)
            {
                var native = platform.MoveBatch(moves.AsReadOnly(), linked.Token);
                foreach (var move in moves)
                {
                    var ack = native.FirstOrDefault(r => r.WindowId == move.WindowId) ?? new(move.WindowId, MotionOutcome.NativeFailure, "Missing native acknowledgment.");
                    var actual = platform.Observe(move.Identity);
                    var hostCamera = CameraFor(live.Session.Camera, actual.Window is { } aw ? HostKeyOf(aw.ScreenBounds, topology) : null);
                    if (ack.Outcome == MotionOutcome.Applied && actual is { Outcome: MotionOutcome.Applied, Window: { State: SavedWindowState.Normal } found } && found.ScreenBounds == move.Target)
                    {
                        windows[move.WindowId] = desired[move.WindowId];
                        acknowledged[move.WindowId] = new(found.ScreenBounds, hostCamera, SavedWindowState.Normal, true);
                    }
                    else
                    {
                        if (ack.Outcome == MotionOutcome.Applied) ack = ack with { Outcome = MotionOutcome.VerificationFailed, Message = "Native target was not confirmed." };
                        // An unchanged baseline can be a self-parking rectangle, not world geometry.
                        // A failed no-op never replaces the authoritative source with that rectangle.
                        if (actual.Window is { } observed && actual.Outcome == MotionOutcome.Applied &&
                            (observed.State != SavedWindowState.Normal || observed.ScreenBounds != move.ExpectedBounds))
                        {
                            if (parkedTargets.Contains(move.WindowId) && ack.Outcome == MotionOutcome.VerificationFailed &&
                                ack.ObservedBounds == observed.ScreenBounds && observed.State == SavedWindowState.Normal)
                            {
                                // A confirmed self-parking resize can supply its actual size, never a world position.
                                var targetWorld = desired[move.WindowId];
                                windows[move.WindowId] = targetWorld.Move(new(targetWorld.Bounds.Position,
                                    new(observed.ScreenBounds.Width, observed.ScreenBounds.Height)));
                                acknowledged[move.WindowId] = new(observed.ScreenBounds, hostCamera, SavedWindowState.Normal, true);
                            }
                            else ReconcileOverviewActual(windows[move.WindowId], observed, hostCamera, windows, acknowledged);
                        }
                    }
                    results[move.WindowId] = ack;
                }
            }
            // Never acknowledge a self-move against an older model after Escape/Recovery.
            // The queued fresh normal-mode reconciliation will then observe any admitted native change.
            if (!OverviewActive(draftId, baseline) || !controller.Dispatch(new FinishOverviewApply(draftId,
                live.Session.Windows.Select(w => windows[w.Id]).ToArray())).Applied)
                return results.Values.Append(new MotionResult(Guid.Empty, MotionOutcome.Cancelled, "Native admission completed, but Overview was superseded.")).ToArray();
            foreach (var pair in acknowledged) observations[pair.Key] = pair.Value;
            overviewBaseline = null;
            var completed = results.Values.ToArray();
            Publish(CurrentState(), completed);
            return Array.AsReadOnly(completed);
        }
        catch (Exception ex)
        {
            RequestRecovery(); controller.Dispatch(new RequestRecovery());
            var failed = new MotionResult(Guid.Empty, MotionOutcome.NativeFailure, ex.Message);
            Publish(ManagementState.RecoveryRequired, [failed]); return [failed];
        }
        finally { mutation.Release(); }
    }

    private bool OverviewActive(Guid draftId, OverviewBaseline? baseline)
    {
        var current = controller.Snapshot;
        return initialized && !closed && !journalBlocked && !startup && Volatile.Read(ref recovery) == 0 &&
            baseline?.DraftId == draftId && baseline.Epoch == Volatile.Read(ref epoch) &&
            current.Mode == ComposerMode.Overview && current.Draft?.Id == draftId && current.Session.Workspace.Id == baseline.WorkspaceId;
    }

    private static void ReconcileOverviewActual(WindowPlacement source, CapturedWindow actual, CameraState camera,
        IDictionary<Guid, WindowPlacement> windows, IDictionary<Guid, Observation> acknowledged)
    {
        if (actual.State != SavedWindowState.Normal) { windows[source.Id] = source.WithState(actual.State); return; }
        if (!TryRebase(source, actual, camera, out var rebased)) return;
        windows[source.Id] = rebased!;
        acknowledged[source.Id] = new(actual.ScreenBounds, camera, SavedWindowState.Normal, true);
    }
}
