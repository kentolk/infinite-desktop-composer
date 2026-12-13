using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

public sealed partial class WindowManagementEngine
{
    private readonly Dictionary<Guid, MonitorPinAnchor> monitorPins = [];
    private readonly Dictionary<Guid, MonitorPinAnchor> suspendedPins = [];
    private readonly HashSet<Guid> visiblePending = [];
    private readonly HashSet<Guid> monitorRecapture = [];

    private void OnLifecycleInvalidated(object? sender, EventArgs args) => NotifyLifecycleChanged();

    /// <summary>A hint only. One dirty bit coalesces callbacks; the worker reads current validated identities.</summary>
    public void NotifyLifecycleChanged()
    {
        lock (queueGate)
        {
            if (closed) return;
            lifecyclePending = true;
            if (workerActive) return;
            workerActive = true;
            worker = Task.Run(ProcessAsync);
        }
    }

    /// <summary>Release the current native session safely before changing logical workspace.</summary>
    public async Task<ComposerCommandResult> SwitchWorkspaceAsync(WorkspaceSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        await RestoreAsync(false, cancellationToken).ConfigureAwait(false);
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!CanManage(controller.Snapshot) || document is { PendingEntries.Count: > 0 })
                return new(false, "Restore current managed windows before switching workspace.", controller.Snapshot);
            var result = controller.Dispatch(new SwitchWorkspace(session));
            if (result.Applied)
            {
                monitorPins.Clear(); suspendedPins.Clear(); visiblePending.Clear(); monitorRecapture.Clear();
                Publish(CurrentState(), []);
            }
            return result;
        }
        finally { mutation.Release(); }
    }

    private bool TryReplace(ComposerSnapshot live, WindowPlacement placement) => CanManage(controller.Snapshot) &&
        controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id,
            live.Session.Windows.Select(w => w.Id == placement.Id ? placement : w).ToArray())).Applied;

    private void ForgetMonitorPin(Guid id)
    {
        monitorPins.Remove(id); suspendedPins.Remove(id); visiblePending.Remove(id); monitorRecapture.Remove(id);
    }

    private void PruneMonitorPins(ComposerSnapshot live)
    {
        var removed = false;
        var present = live.Session.Windows.Select(w => w.Id).ToHashSet();
        foreach (var id in bindings.Keys.Where(id => !present.Contains(id)).ToArray())
        {
            // The recovery document still owns the nonce and before-image until durable acknowledgement.
            bindings.Remove(id); observations.Remove(id); ForgetMonitorPin(id);
            removed = true;
        }
        foreach (var id in monitorPins.Keys.Concat(suspendedPins.Keys).Distinct().Where(id => !present.Contains(id)).ToArray())
            ForgetMonitorPin(id);
        if (removed) Publish(CurrentState(), []);
    }

    private async Task<bool> TryDropBindingAsync(ComposerSnapshot live, Guid id, NativeWindowIdentity identity)
    {
        if (platform is IWindowLifetimeVerifier verifier && verifier.IsLifetimeClosed(identity) && document is { } before)
        {
            var after = CopyDocument(before, before.PendingEntries.Where(e => e.WindowId != id));
            try { await journal.WriteAsync(after, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { Block(ex.Message); return true; }
            // Positive closure proof retires only the original obligation, never a replacement HWND.
            document = after;
            ReleaseIdentitySafely(identity);
        }
        if (!CanManage(controller.Snapshot) || !controller.Dispatch(new ReplaceManagedWindows(live.Version,
            live.Session.Workspace.Id, live.Session.Windows.Where(w => w.Id != id).ToArray())).Applied) return false;
        bindings.Remove(id); observations.Remove(id); ForgetMonitorPin(id);
        // The tracked window is gone; leave a live placeholder unless it was merely replaced.
        if (live.Session.Windows.FirstOrDefault(w => w.Id == id) is { } dropped) RecordPhantomClosed(dropped, identity);
        Publish(CurrentState(), [new(id, MotionOutcome.IdentityMismatch,
            document?.PendingEntries.Any(e => e.WindowId == id) == true
                ? "Live binding removed; original recovery identity retained without reassignment."
                : "Closed window removed after durable acknowledgement.")]);
        return true;
    }

    private async Task RetireClosedObligationsAsync()
    {
        if (platform is not IWindowLifetimeVerifier verifier || document is not { PendingEntries.Count: > 0 } before) return;
        var closedEntries = before.PendingEntries.Where(e => !bindings.ContainsKey(e.WindowId) && verifier.IsLifetimeClosed(e.Identity)).ToArray();
        if (closedEntries.Length == 0) return;
        var ids = closedEntries.Select(e => e.WindowId).ToHashSet();
        var after = CopyDocument(before, before.PendingEntries.Where(e => !ids.Contains(e.WindowId)));
        try { await journal.WriteAsync(after, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { Block(ex.Message); return; }
        document = after;
        foreach (var entry in closedEntries) ReleaseIdentitySafely(entry.Identity);
        Publish(CurrentState(), closedEntries.Select(e => new MotionResult(e.WindowId, MotionOutcome.NotFound,
            "Closed window acknowledged; no replacement was adopted.")).ToArray());
    }

    private void UpdateMonitorAnchor(WindowPlacement placement, PixelRect actual, DesktopTopology topology)
    {
        if (placement.PinState is not { } pin || suspendedPins.ContainsKey(placement.Id)) return;
        if (MonitorPinGeometry.TryCapture(actual, topology, out var anchor) &&
            (pin.MonitorId is null || pin.MonitorId == anchor!.MonitorId)) monitorPins[placement.Id] = anchor!;
    }

    /// <returns>True when a model CAS was attempted: the caller must restart from a fresh snapshot.</returns>
    private bool ReconcileMonitorPin(ComposerSnapshot live, WindowPlacement placement, NativeWindowIdentity identity,
        CapturedWindow actual, DesktopTopology topology, long expectedEpoch, List<MotionResult> results, out bool skipWindow)
    {
        skipWindow = false;
        if (topology.Monitors.Count == 0) return false; // An incomplete topology read is not proof of disconnection.
        var hostCamera = CameraFor(live.Session.Camera, HostKeyOf(actual.ScreenBounds, topology));
        if (placement.PinState is { } pin)
        {
            if (monitorRecapture.Contains(placement.Id))
            {
                // Fresh external geometry supersedes an old anchor even when device IDs were temporarily unknown.
                if (actual.State != SavedWindowState.Normal || !MonitorPinGeometry.TryCapture(actual.ScreenBounds, topology, out var fresh)) return false;
                if (!TryRebase(placement, actual, hostCamera, out var reanchored)) return false;
                reanchored = reanchored!.Pin(new(new(actual.ScreenBounds.Left, actual.ScreenBounds.Top), fresh!.MonitorId));
                if (Volatile.Read(ref epoch) == expectedEpoch && TryReplace(live, reanchored))
                {
                    monitorRecapture.Remove(placement.Id); monitorPins[placement.Id] = fresh;
                    observations[placement.Id] = new(actual.ScreenBounds, hostCamera, SavedWindowState.Normal, true);
                    Publish(CurrentState(), []);
                }
                return true;
            }
            if (monitorPins.TryGetValue(placement.Id, out var previousAnchor) && pin.MonitorId is not null && pin.MonitorId != previousAnchor.MonitorId)
                monitorPins.Remove(placement.Id);
            if (!monitorPins.ContainsKey(placement.Id)) UpdateMonitorAnchor(placement, actual.ScreenBounds, topology);
            if (!monitorPins.TryGetValue(placement.Id, out var anchor)) return false;
            var present = topology.Monitors.Any(m => m.PersistentId == anchor.MonitorId);
            if (!present)
            {
                // A failed/ambiguous device-path query is not evidence that the physical monitor left.
                if (topology.Monitors.Any(m => m.PersistentId is null)) return false;
                WindowPlacement? free;
                if (actual.State == SavedWindowState.Normal)
                {
                    if (!TryRebase(placement, actual, hostCamera, out free))
                    { results.Add(new(placement.Id, MotionOutcome.Unrepresentable)); skipWindow = true; return false; }
                }
                else if (!WindowPinningGeometry.TryUnpin(placement, hostCamera, out free))
                { results.Add(new(placement.Id, MotionOutcome.Unrepresentable)); skipWindow = true; return false; }
                if (Volatile.Read(ref epoch) == expectedEpoch && TryReplace(live, free!.WithState(actual.State)))
                {
                    suspendedPins[placement.Id] = anchor; monitorPins.Remove(placement.Id); visiblePending.Add(placement.Id);
                    var old = observations.GetValueOrDefault(placement.Id);
                    observations[placement.Id] = new(actual.State == SavedWindowState.Normal ? actual.ScreenBounds : old?.Bounds ?? actual.ScreenBounds,
                        hostCamera, actual.State, actual.State == SavedWindowState.Normal || old?.HasNormal == true);
                    Publish(CurrentState(), []);
                }
                return true;
            }
            if (MonitorPinGeometry.TryResolve(anchor, topology, out var target))
            {
                if (target.Left != pin.Position.X || target.Top != pin.Position.Y ||
                    target.Width != placement.Bounds.Size.Width || target.Height != placement.Bounds.Size.Height)
                {
                    if (actual.State != SavedWindowState.Normal) return false;
                    return MoveMonitorTarget(live, placement, identity, actual, anchor, target, topology, expectedEpoch, false, results, out skipWindow);
                }
            }
            return false;
        }
        // An explicit controller removal/unpin of an active pin cancels its monitor association.
        monitorPins.Remove(placement.Id);
        if (!suspendedPins.TryGetValue(placement.Id, out var suspended) || actual.State != SavedWindowState.Normal) return false;
        if (topology.Monitors.Any(m => m.PersistentId == suspended.MonitorId))
        {
            if (!MonitorPinGeometry.TryResolve(suspended, topology, out var target))
            { results.Add(new(placement.Id, MotionOutcome.Unrepresentable)); skipWindow = true; return false; }
            return MoveMonitorTarget(live, placement, identity, actual, suspended, target, topology, expectedEpoch, true, results, out skipWindow);
        }
        if (visiblePending.Contains(placement.Id) && MonitorPinGeometry.TryMakeVisible(actual.ScreenBounds, topology, out var visible))
            return MoveMonitorTarget(live, placement, identity, actual, null, visible, topology, expectedEpoch, false, results, out skipWindow);
        return false;
    }

    private bool MoveMonitorTarget(ComposerSnapshot live, WindowPlacement placement, NativeWindowIdentity identity,
        CapturedWindow actual, MonitorPinAnchor? anchor, PixelRect target, DesktopTopology topology, long expectedEpoch, bool resume,
        List<MotionResult> results, out bool skipWindow)
    {
        skipWindow = true;
        if (!CanManage(controller.Snapshot) || controller.Snapshot.Version != live.Version || Volatile.Read(ref epoch) != expectedEpoch) return false;
        var hostCamera = CameraFor(live.Session.Camera, HostKeyOf(target, topology));
        if (!TryRebase(placement, new(identity, target, actual.Placement, actual.State), hostCamera, out var changed))
        { results.Add(new(placement.Id, MotionOutcome.Unrepresentable)); return false; }
        if (anchor is not null) changed = changed!.Pin(new(new(target.Left, target.Top), anchor.MonitorId));
        if (actual.ScreenBounds != target)
        {
            var acknowledgments = platform.MoveBatch([new(placement.Id, identity, target)], CancellationToken.None);
            var ack = acknowledgments.FirstOrDefault(r => r.WindowId == placement.Id);
            if (ack is not null) results.Add(ack);
            if (ack?.ObservedBounds is { IsUsable: true } observed &&
                (ack.Outcome == MotionOutcome.Applied && observed == target || ack.Outcome == MotionOutcome.VerificationFailed))
                observations[placement.Id] = new(observed, hostCamera, SavedWindowState.Normal, true);
            if (ack is not { Outcome: MotionOutcome.Applied } || ack.ObservedBounds != target) return false;
        }
        if (Volatile.Read(ref epoch) == expectedEpoch && TryReplace(live, changed!))
        {
            observations[placement.Id] = new(target, hostCamera, SavedWindowState.Normal, true);
            visiblePending.Remove(placement.Id);
            if (resume) suspendedPins.Remove(placement.Id);
            if (anchor is not null) monitorPins[placement.Id] = anchor;
            Publish(CurrentState(), results);
        }
        return true;
    }
}
