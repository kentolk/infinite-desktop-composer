using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Application.Hud;

public sealed record HudPlacementPlan(ProjectionMonitor Monitor, PixelRect Bounds);

/// <summary>Physical-pixel placement of the compact status indicator; the saved monitor choice is never rewritten.</summary>
public static class HudPlacement
{
    public const double WidthDip = 300;
    public const double HeightDip = 40;
    public const double BottomMarginDip = 8;

    public static bool TryCreate(DesktopTopology topology, string? monitorId, out HudPlacementPlan? plan)
    {
        ArgumentNullException.ThrowIfNull(topology);
        plan = null;
        var selected = monitorId is null ? null : topology.Monitors.FirstOrDefault(m =>
            StringComparer.Ordinal.Equals(m.PersistentId, monitorId));
        // An unavailable choice may fall back, but a connected device with unknown DPI cannot be guessed.
        var monitor = selected ?? topology.Monitors.FirstOrDefault(m => m.IsPrimary && m.Dpi is not null)
            ?? topology.Monitors.FirstOrDefault(m => m.Dpi is not null);
        if (monitor?.Dpi is not { } dpi) return false;
        var area = monitor.WorkArea;
        var left = Math.Ceiling(area.Left); var top = Math.Ceiling(area.Top);
        var right = Math.Floor(area.Right); var bottom = Math.Floor(area.Bottom);
        if (left < int.MinValue || top < int.MinValue || right > int.MaxValue || bottom > int.MaxValue
            || right <= left || bottom <= top) return false;
        var width = Math.Min(right - left, Math.Ceiling(WidthDip * dpi.ScaleX));
        var height = Math.Min(bottom - top, Math.Ceiling(HeightDip * dpi.ScaleY));
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1
            || width > int.MaxValue || height > int.MaxValue) return false;
        var margin = Math.Min(bottom - top - height, Math.Ceiling(BottomMarginDip * dpi.ScaleY));
        var x = left + Math.Floor((right - left - width) / 2);
        var y = bottom - margin - height;
        plan = new(monitor, new(checked((int)x), checked((int)y), checked((int)(x + width)), checked((int)(y + height))));
        return true;
    }
}
