using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Management;

public sealed partial class WindowsWindowMotionPlatform
{
    /// <summary>Placement-only DPI probes do not run in the per-frame movement topology path.</summary>
    public DesktopTopology ReadPlacementTopology()
    {
        var topology = ReadTopology();
        var failures = new List<ProbeFailure>();
        return new(topology.Monitors.Select(monitor =>
        {
            uint? dpi = null;
            if (long.TryParse(monitor.RuntimeId, out var handle))
            {
                var bounds = new NativeMethods.Rect { Left = checked((int)monitor.Bounds.Left), Top = checked((int)monitor.Bounds.Top),
                    Right = checked((int)monitor.Bounds.Right), Bottom = checked((int)monitor.Bounds.Bottom) };
                dpi = Coordinates.MonitorDpiProbe.Measure(checked((nint)handle), bounds, failures);
            }
            return new ProjectionMonitor(monitor.RuntimeId, monitor.Bounds, monitor.WorkArea, monitor.IsPrimary,
                dpi is { } measured ? new DpiScale(measured, measured) : null, monitor.PersistentId);
        }));
    }
}
