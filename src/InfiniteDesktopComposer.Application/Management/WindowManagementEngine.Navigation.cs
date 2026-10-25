using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

public sealed partial class WindowManagementEngine
{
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

                observations.TryGetValue(windowId, out var previous);
                if (placement.State != SavedWindowState.Normal || previous is not null &&
                    (previous.State != SavedWindowState.Normal || previous.Bounds != actual.ScreenBounds))
                {
                    var anchor = previous is { HasNormal: true } ? previous.Camera : live.Session.Camera;
                    if (!TryRebase(placement, actual, anchor, out var rebased)) return new(windowId, MotionOutcome.Unrepresentable);
                    if (TryReplace(live, rebased!))
                    {
                        observations[windowId] = new(actual.ScreenBounds, anchor, SavedWindowState.Normal, true);
                        Publish(CurrentState(), []);
                    }
                    continue;
                }
                // A parked rectangle confirmed by our own move is not the target's world position.
                var topology = platform.ReadTopology();
                var monitor = topology.Monitors.OrderByDescending(m => m.IsPrimary)
                    .ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).FirstOrDefault();
                if (monitor is null) return new(windowId, MotionOutcome.NoMonitors);
                if (!CameraNavigation.TryCenter(placement, monitor, live.Session.Camera, out var target))
                    return new(windowId, MotionOutcome.Unrepresentable, "The target cannot be safely centered in the current work area.");
                if (!CanManage(controller.Snapshot)) return new(windowId, MotionOutcome.Blocked);
                if (!controller.Dispatch(new NavigateCamera(live.Version, live.Session.Workspace.Id, windowId, target!)).Applied) continue;
                var accepted = new MotionResult(windowId, MotionOutcome.Applied, "Camera target accepted.");
                Publish(CurrentState(), [accepted]); return accepted;
            }
        }
        finally { mutation.Release(); }
    }
}
