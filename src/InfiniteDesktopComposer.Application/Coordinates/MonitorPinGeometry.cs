using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Application.Coordinates;

/// <summary>Runtime return position relative to a stable physical monitor, in physical pixels.</summary>
public sealed record MonitorPinAnchor(string MonitorId, PixelRect RelativeBounds);

/// <summary>Pure geometry for losing and regaining a monitor. No runtime monitor handle is an identity.</summary>
public static class MonitorPinGeometry
{
    private const int MinimumNative = -30000;
    private const int MaximumNative = 30000;
    private const int ReachableTitleWidth = 64;
    private const int ReachableTitleHeight = 32;

    public static bool TryCapture(PixelRect bounds, DesktopTopology topology, out MonitorPinAnchor? anchor)
    {
        ArgumentNullException.ThrowIfNull(topology);
        anchor = null;
        if (!Bounded(bounds)) return false;
        var monitor = topology.Monitors.Select(m => (Monitor: m, Overlap: Overlap(bounds, m.Bounds)))
            .Where(item => item.Overlap > 0).OrderByDescending(item => item.Overlap)
            .ThenByDescending(item => item.Monitor.IsPrimary)
            .ThenBy(item => item.Monitor.PersistentId, StringComparer.Ordinal)
            .ThenBy(item => item.Monitor.Bounds.Left).ThenBy(item => item.Monitor.Bounds.Top)
            .ThenBy(item => item.Monitor.RuntimeId, StringComparer.Ordinal)
            .Select(item => item.Monitor).FirstOrDefault();
        if (monitor?.PersistentId is not { } id || !TryInt(monitor.Bounds.Left, out var x) || !TryInt(monitor.Bounds.Top, out var y)) return false;
        if (!TryRect((long)bounds.Left - x, (long)bounds.Top - y, bounds.Width, bounds.Height, false, out var relative)) return false;
        anchor = new(id, relative);
        return true;
    }

    public static bool TryResolve(MonitorPinAnchor anchor, DesktopTopology topology, out PixelRect bounds)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(topology);
        bounds = default;
        if (string.IsNullOrWhiteSpace(anchor.MonitorId) || !anchor.RelativeBounds.IsUsable) return false;
        var monitor = topology.Monitors.SingleOrDefault(m => StringComparer.Ordinal.Equals(m.PersistentId, anchor.MonitorId));
        if (monitor is null || !TryInt(monitor.Bounds.Left, out var x) || !TryInt(monitor.Bounds.Top, out var y) || !TryArea(monitor.WorkArea, out var work)) return false;
        var relative = anchor.RelativeBounds;
        if (!TryRect((long)x + relative.Left, (long)y + relative.Top, relative.Width, relative.Height, true, out var original)) return false;
        // Position is clamped so the reachable-title region stays inside the work area, but the
        // window keeps its original size: clamping size here would silently resize restored windows.
        var width = Math.Min(ReachableTitleWidth, Math.Min(original.Width, work.Width));
        var height = Math.Min(ReachableTitleHeight, Math.Min(original.Height, work.Height));
        var left = Math.Clamp((long)original.Left, (long)work.Left - original.Width + width, work.Right - width);
        var top = Math.Clamp((long)original.Top, work.Top, work.Bottom - height);
        return TryRect(left, top, original.Width, original.Height, true, out bounds);
    }

    public static bool TryMakeVisible(PixelRect bounds, DesktopTopology topology, out PixelRect visible)
    {
        ArgumentNullException.ThrowIfNull(topology);
        visible = default;
        if (!bounds.IsUsable || bounds.Width > MaximumNative - MinimumNative || bounds.Height > MaximumNative - MinimumNative) return false;
        var areas = topology.Monitors.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top).ThenBy(m => m.RuntimeId, StringComparer.Ordinal);
        if (Bounded(bounds) && areas.Any(m => TryArea(m.WorkArea, out var area) && TitleReachable(bounds, area)))
        {
            visible = bounds;
            return true;
        }
        foreach (var monitor in areas)
        {
            if (!TryArea(monitor.WorkArea, out var work)) continue;
            var left = bounds.Width <= work.Width ? Math.Clamp((long)bounds.Left, work.Left, work.Right - bounds.Width) : work.Left;
            var top = bounds.Height <= work.Height ? Math.Clamp((long)bounds.Top, work.Top, work.Bottom - bounds.Height) : work.Top;
            if (TryRect(left, top, bounds.Width, bounds.Height, true, out visible)) return true;
        }
        return false;
    }

    private static bool TitleReachable(PixelRect bounds, PixelRect work)
    {
        var width = Math.Min(ReachableTitleWidth, Math.Min(bounds.Width, work.Width));
        var height = Math.Min(ReachableTitleHeight, Math.Min(bounds.Height, work.Height));
        return bounds.Top >= work.Top && bounds.Top <= work.Bottom - height
            && Math.Min(bounds.Right, work.Right) - (long)Math.Max(bounds.Left, work.Left) >= width;
    }

    private static double Overlap(PixelRect bounds, ScreenRect monitor) =>
        Math.Max(0, Math.Min(bounds.Right, monitor.Right) - Math.Max(bounds.Left, monitor.Left))
        * Math.Max(0, Math.Min(bounds.Bottom, monitor.Bottom) - Math.Max(bounds.Top, monitor.Top));

    private static bool TryArea(ScreenRect area, out PixelRect rectangle)
    {
        rectangle = default;
        if (!TryInt(area.Left, out var left) || !TryInt(area.Top, out var top) || !TryInt(area.Right, out var right) || !TryInt(area.Bottom, out var bottom)) return false;
        rectangle = new(left, top, right, bottom);
        return rectangle.IsUsable;
    }

    private static bool TryInt(double value, out int integer)
    {
        integer = 0;
        if (!double.IsFinite(value) || value < int.MinValue || value > int.MaxValue || value != Math.Truncate(value)) return false;
        integer = (int)value;
        return true;
    }

    private static bool TryRect(long left, long top, long width, long height, bool native, out PixelRect rectangle)
    {
        rectangle = default;
        if (width <= 0 || height <= 0 || left < int.MinValue || top < int.MinValue || left > int.MaxValue || top > int.MaxValue
            || width > int.MaxValue - left || height > int.MaxValue - top) return false;
        rectangle = new((int)left, (int)top, (int)(left + width), (int)(top + height));
        return !native || Bounded(rectangle);
    }

    private static bool Bounded(PixelRect bounds) => bounds.IsUsable && bounds.Left >= MinimumNative && bounds.Top >= MinimumNative
        && bounds.Right <= MaximumNative && bounds.Bottom <= MaximumNative;
}
