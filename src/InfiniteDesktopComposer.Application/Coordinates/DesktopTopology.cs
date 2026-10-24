using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Application.Coordinates;

public enum PinMonitorState { Unspecified, Available, Unavailable }

/// <summary>An immutable snapshot; physical monitor gaps remain absent from visible regions.</summary>
public sealed class DesktopTopology
{
    public DesktopTopology(IEnumerable<ProjectionMonitor> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var copy = monitors.ToArray();
        var runtimeIds = new HashSet<string>(StringComparer.Ordinal);
        var persistentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var monitor in copy)
        {
            ArgumentNullException.ThrowIfNull(monitor);
            if (!runtimeIds.Add(monitor.RuntimeId) || (monitor.PersistentId is { } id && !persistentIds.Add(id)))
                throw new ArgumentException("Monitor identities must be unique.", nameof(monitors));
        }
        Monitors = Array.AsReadOnly(copy);
    }

    public IReadOnlyList<ProjectionMonitor> Monitors { get; }

    public IReadOnlyList<ProjectionMonitor> Intersecting(ScreenRect rectangle, bool useWorkArea = false)
    {
        ArgumentNullException.ThrowIfNull(rectangle);
        return Array.AsReadOnly(Monitors.Where(m => (useWorkArea ? m.WorkArea : m.Bounds).Intersects(rectangle)).ToArray());
    }

    public PinMonitorState GetPinMonitorState(PinState pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return pin.MonitorId is not { } id ? PinMonitorState.Unspecified
            : Monitors.Any(m => StringComparer.Ordinal.Equals(m.PersistentId, id)) ? PinMonitorState.Available : PinMonitorState.Unavailable;
    }

    public bool TryGetVisibleWorldRegions(CameraState camera, out IReadOnlyList<VirtualRect>? regions)
    {
        ArgumentNullException.ThrowIfNull(camera);
        regions = null;
        var normal = new CameraState(camera.Position, 1);
        var result = new List<VirtualRect>();
        foreach (var monitor in Monitors)
        {
            if (!CoordinateTransform.TryScreenRectToWorld(monitor.Bounds, normal, new(0, 0), out var region)) return false;
            result.Add(region!);
        }
        regions = result.AsReadOnly();
        return true;
    }
}
