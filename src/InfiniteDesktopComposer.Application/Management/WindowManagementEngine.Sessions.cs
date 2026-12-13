using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

public sealed partial class WindowManagementEngine
{
    public async Task<MotionResult> RestoreSavedWindowAsync(WindowPlacement saved, WindowSelection selection,
        long expectedInputRevision, SavedMonitorPin? monitorPin = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(saved); ArgumentNullException.ThrowIfNull(selection);
        if (monitorPin is not null && monitorPin.WindowId != saved.Id) return new(saved.Id, MotionOutcome.Conflict);
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        CapturedWindow? captured = null; var durable = false;
        using var admitted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void CancelChanged(object? sender, ComposerSnapshot state)
        {
            if (state.InputRevision != expectedInputRevision || state.Mode != ComposerMode.Normal || state.Session.Workspace.Id != saved.WorkspaceId)
                admitted.Cancel();
        }
        store.Changed += CancelChanged;
        try
        {
            var live = controller.Snapshot;
            if (!CanManage(live) || live.Mode != ComposerMode.Normal) return new(saved.Id, MotionOutcome.Blocked);
            if (live.InputRevision != expectedInputRevision) return new(saved.Id, MotionOutcome.Cancelled);
            if (live.Session.Windows.SingleOrDefault(w => w.Id == saved.Id) != saved) return new(saved.Id, MotionOutcome.Conflict, "Saved definition changed before restoration.");
            if (bindings.TryGetValue(saved.Id, out var bound))
            {
                if (bound.HandleValue != selection.HandleValue || bound.ProcessId != selection.ProcessId ||
                    !StringComparer.OrdinalIgnoreCase.Equals(bound.ExecutablePath, selection.ExecutablePath) || bound.ClassName != selection.ClassName)
                    return new(saved.Id, MotionOutcome.IdentityMismatch);
                var existing = platform.Observe(bound);
                return new(saved.Id, existing.Window is not null && existing.Outcome == MotionOutcome.Applied ? MotionOutcome.Applied : existing.Outcome,
                    "Saved window already has a verified live binding.");
            }
            if (bindings.Values.Any(identity => identity.HandleValue == selection.HandleValue))
                return new(saved.Id, MotionOutcome.Ambiguous, "The runtime window is already owned by another saved placement.");
            if (document?.PendingEntries.Any(entry => entry.WindowId != saved.Id && entry.Identity.HandleValue == selection.HandleValue) == true)
                return new(saved.Id, MotionOutcome.Blocked, "The HWND is reserved by another original recovery obligation.");
            var previous = document?.PendingEntries.SingleOrDefault(entry => entry.WindowId == saved.Id);
            CaptureResult read;
            if (previous is not null)
            {
                if (previous.Identity.HandleValue != selection.HandleValue || previous.Identity.ProcessId != selection.ProcessId ||
                    !StringComparer.OrdinalIgnoreCase.Equals(previous.Identity.ExecutablePath, selection.ExecutablePath) || previous.Identity.ClassName != selection.ClassName)
                    return new(saved.Id, MotionOutcome.Blocked, "Resolve the original recovery obligation before rebinding this saved window.");
                read = platform.Observe(previous.Identity); durable = true;
            }
            else read = platform.Capture(selection);
            if (read.Outcome != MotionOutcome.Applied || read.Window is null) return new(saved.Id, read.Outcome, read.Message, read.NativeError);
            captured = read.Window;
            var topology = platform.ReadTopology();
            if (!TrySavedTarget(saved, monitorPin, captured, live.Session.Camera.Fallback, topology, out var effective, out var target, out var suspend))
                return new(saved.Id, topology.Monitors.Count == 0 ? MotionOutcome.NoMonitors : MotionOutcome.Unrepresentable);
            if (previous is null)
            {
                var original = document is { PendingEntries.Count: > 0 } ? document : new RecoveryDocument(1, Guid.NewGuid(), saved.WorkspaceId, DateTimeOffset.UtcNow, live.Session.Camera.Fallback, []);
                var updated = CopyDocument(original, original.PendingEntries.Append(new RecoveryEntry(saved.Id, captured.Identity,
                    captured.ScreenBounds, captured.Placement, captured.State)));
                try { await journal.WriteAsync(updated, cancellationToken).ConfigureAwait(false); }
                catch (Exception error) when (error is not OperationCanceledException)
                { Block(error.Message); return new(saved.Id, MotionOutcome.JournalFailure, error.Message); }
                document = updated; durable = true;
            }
            live = controller.Snapshot;
            if (!CanManage(live) || live.Mode != ComposerMode.Normal || live.InputRevision != expectedInputRevision || admitted.IsCancellationRequested)
                return new(saved.Id, MotionOutcome.Cancelled, "Saved restoration was superseded after journaling.");
            if (live.Session.Windows.SingleOrDefault(w => w.Id == saved.Id) != saved)
                return new(saved.Id, MotionOutcome.Conflict, "Saved definition changed while journaling.");
            var ack = platform is ISavedWindowStatePlatform states
                ? states.ApplySavedState(saved.Id, captured.Identity, target, saved.State, admitted.Token)
                : saved.State == SavedWindowState.Normal && captured.State == SavedWindowState.Normal
                    ? platform.MoveBatch([new(saved.Id, captured.Identity, target, captured.ScreenBounds)], admitted.Token).Single()
                    : new MotionResult(saved.Id, MotionOutcome.NonNormal, "Saved show-state restoration is unavailable.");
            var actual = platform.Observe(captured.Identity);
            if (ack.Outcome != MotionOutcome.Applied) { Publish(CurrentState(), [ack]); return ack; }
            if (actual.Window is not { } observed || actual.Outcome != MotionOutcome.Applied || observed.State != saved.State ||
                saved.State == SavedWindowState.Normal && observed.ScreenBounds != target)
                return new(saved.Id, MotionOutcome.VerificationFailed, "Saved geometry or show state was not confirmed.");
            var hostCamera = CameraFor(live.Session.Camera, HostKeyOf(observed.ScreenBounds, topology));
            while (true)
            {
                live = controller.Snapshot;
                if (!CanManage(live) || live.Mode != ComposerMode.Normal || live.InputRevision != expectedInputRevision || admitted.IsCancellationRequested)
                    return new(saved.Id, MotionOutcome.Cancelled, "An admitted native change retains its original recovery obligation.");
                if (live.Session.Windows.SingleOrDefault(w => w.Id == saved.Id) != saved) return new(saved.Id, MotionOutcome.Conflict);
                if (!controller.Dispatch(new ReplaceManagedWindows(live.Version, saved.WorkspaceId,
                    live.Session.Windows.Select(w => w.Id == saved.Id ? effective! : w).ToArray())).Applied) continue;
                bindings.Add(saved.Id, captured.Identity);
                observations[saved.Id] = new(observed.ScreenBounds, hostCamera, observed.State, observed.State == SavedWindowState.Normal);
                if (monitorPin is not null)
                {
                    if (suspend) { suspendedPins[saved.Id] = monitorPin.Anchor; if (saved.State != SavedWindowState.Normal) visiblePending.Add(saved.Id); }
                    else if (effective!.PinState is not null) monitorPins[saved.Id] = monitorPin.Anchor;
                }
                else if (effective!.PinState is not null) UpdateMonitorAnchor(effective, observed.ScreenBounds, topology);
                var result = new MotionResult(saved.Id, MotionOutcome.Applied, ObservedBounds: observed.ScreenBounds);
                Publish(ManagementState.Managing, [result]); return result;
            }
        }
        catch (OperationCanceledException) { return new(saved.Id, MotionOutcome.Cancelled); }
        catch (Exception error) { return new(saved.Id, MotionOutcome.NativeFailure, error.Message); }
        finally
        {
            store.Changed -= CancelChanged;
            if (captured is not null && !durable) ReleaseIdentitySafely(captured.Identity);
            mutation.Release();
        }
    }

    public async Task<IReadOnlyList<SavedMonitorPin>> GetMonitorPinsAsync(CancellationToken cancellationToken = default)
    {
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var ids = controller.Snapshot.Session.Windows.Select(w => w.Id).ToHashSet();
            return monitorPins.Where(p => ids.Contains(p.Key)).Select(p => new SavedMonitorPin(p.Key, p.Value, false))
                .Concat(suspendedPins.Where(p => ids.Contains(p.Key)).Select(p => new SavedMonitorPin(p.Key, p.Value, true))).ToArray();
        }
        finally { mutation.Release(); }
    }

    public async Task<MotionResult> NormalizeNewSavedBoundsAsync(Guid windowId, CancellationToken cancellationToken = default)
    {
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var live = controller.Snapshot;
                if (!CanManage(live) || !bindings.TryGetValue(windowId, out var identity)) return new(windowId, MotionOutcome.Blocked);
                var placement = live.Session.Windows.SingleOrDefault(w => w.Id == windowId);
                if (placement is null) return new(windowId, MotionOutcome.NotFound);
                if (placement.State == SavedWindowState.Normal || observations.GetValueOrDefault(windowId)?.HasNormal == true)
                    return new(windowId, MotionOutcome.Applied);
                if (platform is not ISavedWindowNormalGeometry geometry || geometry.ReadNormalBounds(identity) is not { } bounds || !Bounded(bounds))
                    return new(windowId, MotionOutcome.Unrepresentable, "Saved normal geometry is unavailable.");
                var actual = platform.Observe(identity);
                if (actual.Window is not { } captured || actual.Outcome != MotionOutcome.Applied) return new(windowId, actual.Outcome);
                if (captured.State != placement.State) return new(windowId, MotionOutcome.Conflict);
                if (!TryRebase(placement, new(identity, bounds, captured.Placement, captured.State), live.Session.Camera.Fallback, out var normal))
                    return new(windowId, MotionOutcome.Unrepresentable);
                if (placement.PinState is not null) normal = normal!.Pin(placement.PinState);
                if (!CanManage(controller.Snapshot)) return new(windowId, MotionOutcome.Cancelled);
                if (!controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id,
                    live.Session.Windows.Select(w => w.Id == windowId ? normal! : w).ToArray())).Applied) continue;
                return new(windowId, MotionOutcome.Applied, "Saved normal bounds recorded without changing native state.");
            }
        }
        finally { mutation.Release(); }
    }

    private static bool TrySavedTarget(WindowPlacement saved, SavedMonitorPin? pin, CapturedWindow captured,
        CameraState camera, DesktopTopology topology, out WindowPlacement? effective, out PixelRect target, out bool suspend)
    {
        effective = saved; target = default; suspend = false;
        if (topology.Monitors.Count == 0) return false;
        if (pin is not null && MonitorPinGeometry.TryResolve(pin.Anchor, topology, out var returned))
        {
            effective = saved.Move(new(saved.Bounds.Position, new(returned.Width, returned.Height))).Pin(new(new(returned.Left, returned.Top), pin.Anchor.MonitorId));
            target = returned; return true;
        }
        var projection = WindowProjector.Project(saved, camera, topology);
        var candidate = projection.NativeBounds;
        if (candidate is null || !Bounded(candidate.Value))
        {
            var width = Math.Round(saved.Bounds.Size.Width); var height = Math.Round(saved.Bounds.Size.Height);
            if (projection.Bounds is null || width is < 1 or > 60000 || height is < 1 or > 60000) return false;
            candidate = Parking(new(0, 0, (int)width, (int)height), topology);
        }
        if (candidate is null) return false;
        target = candidate.Value;
        if (pin is not null && (pin.Suspended || saved.PinState is not null) && topology.Monitors.All(m => m.PersistentId is not null))
        {
            if (!MonitorPinGeometry.TryMakeVisible(target, topology, out target)) return false;
            if (!WindowPinningGeometry.TryUnpin(saved.Pin(new(new(target.Left, target.Top))), camera, out effective)) return false;
            suspend = true;
        }
        return true;
    }
}
