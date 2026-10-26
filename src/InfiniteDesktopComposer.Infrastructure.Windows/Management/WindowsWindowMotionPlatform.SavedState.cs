using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using System.Runtime.InteropServices;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Management;

public sealed partial class WindowsWindowMotionPlatform : ISavedWindowStatePlatform, ISavedWindowNormalGeometry
{
    public MotionResult ApplySavedState(Guid windowId, NativeWindowIdentity identity, PixelRect target,
        SavedWindowState state, CancellationToken cancellationToken) => ApplySavedState(windowId, identity, target, state, cancellationToken, null);

    internal MotionResult ApplySavedState(Guid windowId, NativeWindowIdentity identity, PixelRect target,
        SavedWindowState state, CancellationToken cancellationToken, Action? beforeAdmission)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (windowId == Guid.Empty || !Enum.IsDefined(state)) return new(windowId, MotionOutcome.Ineligible, "Invalid saved window identity or state.");
        if (cancellationToken.IsCancellationRequested) return new(windowId, MotionOutcome.Cancelled);
        if (!InEnvelope(target)) return new(windowId, MotionOutcome.Unrepresentable);
        try
        {
            using var dpi = new MovementNativeMethods.PhysicalDpiScope();
            if (!dpi.Active) return new(windowId, MotionOutcome.NativeFailure, "Physical DPI context unavailable.");
            var valid = Validate(identity, out _);
            if (valid != MotionOutcome.Applied) return new(windowId, valid);
            var topology = ReadTopology();
            if (topology.Monitors.Count == 0) return new(windowId, MotionOutcome.NoMonitors);
            if (!TrySavedWorkspaceBounds(target, topology, out var reachable, out var workspace))
                return new(windowId, MotionOutcome.Unrepresentable, "Saved normal geometry cannot be expressed in a reachable workspace.");
            var placement = MovementNativeMethods.Placement.Empty();
            if (!MovementNativeMethods.GetWindowPlacement(Handle(identity), ref placement))
                return new(windowId, MotionOutcome.NativeFailure, NativeError: Marshal.GetLastPInvokeError());
            // Explicit saved-state application chooses the requested state, not an inherited restore-to-max flag.
            // Never set ASYNCWINDOWPLACEMENT: the Recovery barrier must include the actual native change.
            placement.Flags = 0;
            placement.ShowCommand = state == SavedWindowState.Normal ? 1u : state == SavedWindowState.Minimized ? 2u : 3u;
            placement.Normal = MovementNativeMethods.ToNative(workspace);
            beforeAdmission?.Invoke();
            if (cancellationToken.IsCancellationRequested) return new(windowId, MotionOutcome.Cancelled);
            valid = Validate(identity, out var facts);
            if (valid != MotionOutcome.Applied) return new(windowId, valid);
            if (cancellationToken.IsCancellationRequested) return new(windowId, MotionOutcome.Cancelled);
            if (state == SavedWindowState.Normal && !facts!.IsMinimized && !facts.IsMaximized)
                return MoveSingle(new(windowId, identity, target), cancellationToken);
            if (!MovementNativeMethods.SetWindowPlacement(Handle(identity), in placement))
                return new(windowId, MotionOutcome.NativeFailure, NativeError: Marshal.GetLastPInvokeError());
            var observed = Observe(identity);
            if (observed.Window is not { } window) return new(windowId, observed.Outcome, observed.Message, observed.NativeError);
            if (window.State != state) return new(windowId, MotionOutcome.VerificationFailed, "Saved show state was adjusted by Windows or the application.", ObservedBounds: window.ScreenBounds);
            if (state == SavedWindowState.Normal)
            {
                // SetWindowPlacement deliberately makes a normal rect reachable. Only a separate
                // freshly admitted ordinary move can then reach a valid far parking rectangle.
                return MoveSingle(new(windowId, identity, target), cancellationToken);
            }
            var targetMonitor = SelectSavedMonitor(reachable, topology);
            var actualMonitor = state == SavedWindowState.Maximized ? SelectSavedMonitor(window.ScreenBounds, topology) : targetMonitor;
            var confirmed = window.Placement.NormalWorkspaceBounds == workspace && ReachableState(window, topology)
                && targetMonitor?.RuntimeId == actualMonitor?.RuntimeId;
            return new(windowId, confirmed ? MotionOutcome.Applied : MotionOutcome.VerificationFailed,
                confirmed ? null : "Saved normal geometry, monitor or show state was adjusted by Windows or the application.", ObservedBounds: window.ScreenBounds);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return new(windowId, MotionOutcome.NativeFailure, error.Message); }
    }

    public PixelRect? ReadNormalBounds(NativeWindowIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        try
        {
            using var dpi = new MovementNativeMethods.PhysicalDpiScope();
            if (!dpi.Active) return null;
            var observation = Observe(identity);
            if (observation.Window is not { } window || observation.Outcome != MotionOutcome.Applied) return null;
            if (window.State == SavedWindowState.Normal) return InEnvelope(window.ScreenBounds) ? window.ScreenBounds : null;
            // For a minimized HWND, MonitorFromWindow explicitly uses the rectangle before minimization.
            var monitor = NativeMethods.MonitorFromWindow(Handle(identity), 2);
            var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(), Device = "" };
            if (monitor == 0 || !NativeMethods.GetMonitorInfoW(monitor, ref info) || !FastIdentity(identity)) return null;
            var projection = new ProjectionMonitor(monitor.ToInt64().ToString(), Screen(MovementNativeMethods.ToPixel(info.Monitor)),
                Screen(MovementNativeMethods.ToPixel(info.Work)), (info.Flags & 1) != 0);
            return TryWorkspaceToScreenBounds(window.Placement.NormalWorkspaceBounds, projection, out var bounds) ? bounds : null;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    internal static bool TrySavedWorkspaceBounds(PixelRect target, DesktopTopology topology, out PixelRect physical, out PixelRect workspace)
    {
        ArgumentNullException.ThrowIfNull(topology);
        physical = default; workspace = default;
        if (!InEnvelope(target) || !MonitorPinGeometry.TryMakeVisible(target, topology, out physical)) return false;
        var monitor = SelectSavedMonitor(physical, topology);
        return monitor is not null && TryOffsetBounds(physical, monitor.Bounds.Left - monitor.WorkArea.Left,
            monitor.Bounds.Top - monitor.WorkArea.Top, out workspace);
    }

    internal static bool TryWorkspaceToScreenBounds(PixelRect workspace, ProjectionMonitor monitor, out PixelRect screen)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return TryOffsetBounds(workspace, monitor.WorkArea.Left - monitor.Bounds.Left,
            monitor.WorkArea.Top - monitor.Bounds.Top, out screen);
    }

    private static bool TryOffsetBounds(PixelRect source, double dx, double dy, out PixelRect result)
    {
        result = default;
        if (!source.IsUsable || !double.IsFinite(dx) || !double.IsFinite(dy) || dx != Math.Truncate(dx) || dy != Math.Truncate(dy)
            || dx < int.MinValue || dx > int.MaxValue || dy < int.MinValue || dy > int.MaxValue) return false;
        var left = source.Left + (long)dx; var top = source.Top + (long)dy;
        var right = source.Right + (long)dx; var bottom = source.Bottom + (long)dy;
        if (left < -30000 || top < -30000 || right > 30000 || bottom > 30000) return false;
        result = new((int)left, (int)top, (int)right, (int)bottom); return InEnvelope(result);
    }

    private static ProjectionMonitor? SelectSavedMonitor(PixelRect target, DesktopTopology topology) => topology.Monitors
        .OrderByDescending(monitor => Math.Max(0, Math.Min(target.Right, monitor.Bounds.Right) - Math.Max(target.Left, monitor.Bounds.Left))
            * Math.Max(0, Math.Min(target.Bottom, monitor.Bounds.Bottom) - Math.Max(target.Top, monitor.Bounds.Top)))
        .ThenBy(monitor => Math.Pow(Math.Max(Math.Max(monitor.Bounds.Left - target.Right, target.Left - monitor.Bounds.Right), 0), 2)
            + Math.Pow(Math.Max(Math.Max(monitor.Bounds.Top - target.Bottom, target.Top - monitor.Bounds.Bottom), 0), 2))
        .ThenByDescending(monitor => monitor.IsPrimary).ThenBy(monitor => monitor.RuntimeId, StringComparer.Ordinal).FirstOrDefault();
}
