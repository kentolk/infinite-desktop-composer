using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

internal sealed record DesktopOverviewPresentation(OverviewOpenResult Opened, DesktopTopology Topology,
    PixelRect Bounds, CameraState Camera, ScreenPoint Pointer, int Delta);

/// <summary>The asynchronous desktop entry boundary, independent of the WPF window and native input hook.</summary>
internal static class DesktopOverviewAdmission
{
    internal static async Task OpenAsync(ComposerController controller, DesktopWheelQueue queue,
        DesktopWheelRequest? request, ScreenPoint pointer, int delta,
        Func<Task<OverviewOpenResult>> begin, Func<DesktopTopology> readTopology,
        Func<bool> isActive, Action<DesktopOverviewPresentation> show)
    {
        var source = controller.Snapshot;
        if (!isActive() || source.Mode is not (ComposerMode.Normal or ComposerMode.Inertia)
            || request is not null && (source.InputRevision != request.InputRevision
                || source.Session.Workspace.Id != request.WorkspaceId || !queue.BeginAdmission(request))) return;
        OverviewOpenResult? opened = null;
        var shown = false;
        try
        {
            opened = await begin();
            if (!IsAdmitted()) return;
            // No HWND existed during the await to receive WM_DISPLAYCHANGE/WM_DPICHANGED.
            // Read once now: physical surface bounds and rendering must use the same snapshot.
            var topology = readTopology();
            if (topology.Monitors.Count == 0) return;
            var bounds = new PixelRect(checked((int)topology.Monitors.Min(m => m.Bounds.Left)),
                checked((int)topology.Monitors.Min(m => m.Bounds.Top)),
                checked((int)topology.Monitors.Max(m => m.Bounds.Right)),
                checked((int)topology.Monitors.Max(m => m.Bounds.Bottom)));
            if (!bounds.IsUsable || bounds.Width > int.MaxValue || bounds.Height > int.MaxValue || !IsAdmitted()) return;
            var live = controller.Snapshot;
            if (request is not null && !queue.CompleteAdmission(request, live.InputRevision)) return;
            if (!IsAdmitted()) return;
            show(new(opened, topology, bounds, CameraAt(topology, live.Session.Camera, pointer), pointer, delta));
            shown = true;
        }
        finally
        {
            if (!shown)
            {
                if (request is not null) queue.AbortAdmission(request);
                if (opened?.Applied == true && controller.Snapshot.Draft?.Id == opened.DraftId)
                    controller.Dispatch(new CancelInput(InputCancelReason.User));
            }
        }

        bool IsAdmitted()
        {
            var live = controller.Snapshot;
            return isActive() && opened?.Applied == true && opened.DraftId is not null
                && live.Mode == ComposerMode.Overview && live.Draft?.Id == opened.DraftId
                && live.Session.Workspace.Id == source.Session.Workspace.Id && live.InputRevision == source.InputRevision + 2
                && (request is null || queue.IsCurrent(request));
        }
    }

    /// <summary>The camera of the monitor under the pointer; gaps resolve to the fallback camera.</summary>
    private static CameraState CameraAt(DesktopTopology topology, PerMonitorCamera cameras, ScreenPoint pointer)
    {
        foreach (var monitor in topology.Monitors)
            if (monitor.Bounds.Left <= pointer.X && pointer.X < monitor.Bounds.Right &&
                monitor.Bounds.Top <= pointer.Y && pointer.Y < monitor.Bounds.Bottom)
                return cameras[monitor.PersistentId ?? monitor.RuntimeId];
        return cameras.Fallback;
    }
}
