using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

public sealed partial class WindowManagementEngine
{
    /// <summary>Accepts a normal 1:1 camera without changing desired window geometry or recovery before-images.</summary>
    public async Task<MotionResult> NavigateCanvasAsync(Guid workspaceId, CameraState target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (target is null || target.Zoom != 1)
            return new(Guid.Empty, MotionOutcome.Unrepresentable, "Canvas navigation requires a normal 1:1 camera.");
        var before = controller.Snapshot;
        if (!CanManage(before)) return new(Guid.Empty, MotionOutcome.Blocked, "Management blocks canvas navigation.");
        if (before.Session.Workspace.Id != workspaceId)
            return new(Guid.Empty, MotionOutcome.Cancelled, "The canvas workspace is no longer active.");
        var requestedEpoch = Volatile.Read(ref epoch);
        var requested = controller.Dispatch(new CancelInput(InputCancelReason.NewOperation));
        if (!requested.Applied) return new(Guid.Empty, MotionOutcome.Cancelled, requested.RejectionReason);
        var revision = requested.Snapshot.InputRevision;
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var live = controller.Snapshot;
                if (Volatile.Read(ref recovery) != 0 || live.Mode == ComposerMode.Recovery)
                    return new(Guid.Empty, MotionOutcome.Blocked, "Recovery blocks canvas navigation.");
                if (live.Session.Workspace.Id != workspaceId || live.InputRevision != revision || requestedEpoch != Volatile.Read(ref epoch))
                    return new(Guid.Empty, MotionOutcome.Cancelled, "Canvas navigation was superseded by newer input or workspace state.");
                if (!CanManage(live)) return new(Guid.Empty, MotionOutcome.Blocked);
                if (live.Mode != ComposerMode.Normal)
                    return new(Guid.Empty, MotionOutcome.Cancelled, "A newer operation replaced canvas navigation.");
                // The controller checks this exact version atomically; a newer gesture cannot be replaced after gate admission.
                if (!controller.Dispatch(new NavigateCanvasCamera(live.Version, workspaceId, target)).Applied) continue;
                var accepted = new MotionResult(Guid.Empty, MotionOutcome.Applied, "Canvas camera target accepted.");
                Publish(CurrentState(), [accepted]); return accepted;
            }
        }
        finally { mutation.Release(); }
    }

    /// <summary>Centers desired world geometry without restoring/activating the native target.</summary>
    public async Task<MotionResult> NavigateToAsync(Guid windowId, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref recovery) != 0) return new(windowId, MotionOutcome.Blocked, "Recovery blocks navigation.");
        var requested = controller.Dispatch(new CancelInput(InputCancelReason.NewOperation));
        var inputRevision = requested.Snapshot.InputRevision;
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var live = controller.Snapshot;
                if (!CanManage(live)) return new(windowId, MotionOutcome.Blocked);
                if (live.InputRevision != inputRevision) return new(windowId, MotionOutcome.Cancelled, "Navigation was superseded by newer input.");
                // A newer user gesture wins over a navigation request waiting for the mutation gate.
                if (live.Mode != ComposerMode.Normal) return new(windowId, MotionOutcome.Cancelled, "A newer input operation replaced navigation.");
                if (!bindings.TryGetValue(windowId, out var identity)) return new(windowId, MotionOutcome.NotFound);
                var placement = live.Session.Windows.FirstOrDefault(w => w.Id == windowId);
                if (placement is null) return new(windowId, MotionOutcome.NotFound);
                var observed = platform.Observe(identity);
                if (observed.Outcome != MotionOutcome.Applied || observed.Window is null)
                    return new(windowId, observed.Outcome, observed.Message, observed.NativeError);
                var actual = observed.Window;
                if (actual.State != SavedWindowState.Normal)
                {
                    if (placement.State != actual.State) TryReplace(live, placement.WithState(actual.State));
                    var unavailable = new MotionResult(windowId, MotionOutcome.NonNormal, "Restore the target window to Normal before navigating.");
                    Publish(CurrentState(), [unavailable]); return unavailable;
                }
                if (placement.PinState is not null)
                    return new(windowId, MotionOutcome.Applied, "Pinned window keeps its current screen position.");

                var topology = platform.ReadTopology();
                var hostKey = HostKeyOf(actual.ScreenBounds, topology);
                var hostCamera = CameraFor(live.Session.Camera, hostKey);
                observations.TryGetValue(windowId, out var previous);
                if (placement.State != SavedWindowState.Normal || previous is not null &&
                    (previous.State != SavedWindowState.Normal || previous.Bounds != actual.ScreenBounds))
                {
                    var anchor = previous is { HasNormal: true } ? previous.Camera : hostCamera;
                    if (!TryRebase(placement, actual, anchor, out var rebased)) return new(windowId, MotionOutcome.Unrepresentable);
                    if (TryReplace(live, rebased!))
                    {
                        observations[windowId] = new(actual.ScreenBounds, anchor, SavedWindowState.Normal, true);
                        Publish(CurrentState(), []);
                    }
                    continue;
                }
                // A parked rectangle confirmed by our own move is not the target's world position.
                var monitor = hostKey is null ? null : topology.Monitors.FirstOrDefault(m => (m.PersistentId ?? m.RuntimeId) == hostKey);
                monitor ??= topology.Monitors.OrderByDescending(m => m.IsPrimary)
                    .ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).FirstOrDefault();
                if (monitor is null) return new(windowId, MotionOutcome.NoMonitors);
                if (!CameraNavigation.TryCenter(placement, monitor, hostCamera, out var target))
                    return new(windowId, MotionOutcome.Unrepresentable, "The target cannot be safely centered in the current work area.");
                if (!CanManage(controller.Snapshot)) return new(windowId, MotionOutcome.Blocked);
                var monitorKey = monitor.PersistentId ?? monitor.RuntimeId;
                if (!controller.Dispatch(new NavigateCamera(live.Version, live.Session.Workspace.Id, windowId, target!, monitorKey)).Applied) continue;
                var accepted = new MotionResult(windowId, MotionOutcome.Applied, "Camera target accepted.");
                Publish(CurrentState(), [accepted]); return accepted;
            }
        }
        finally { mutation.Release(); }
    }
}
