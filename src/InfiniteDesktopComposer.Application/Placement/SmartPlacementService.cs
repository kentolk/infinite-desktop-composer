using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Application.Placement;

public sealed record SmartPlacementEvaluation(IReadOnlyList<PlacementCandidate> Candidates, int TestedCandidateCount);

public sealed class SmartPlacementService : ISmartPlacementService
{
    public const int MaximumCandidates = 1024;
    public const int MaximumResults = 16;
    private readonly DesktopTopology topology;
    private readonly double gapDip, minimumWidthDip, minimumHeightDip;
    private sealed record Region(ScreenRect WorkArea, double Width, double Height, double GapX, double GapY, bool Fits, ProjectionMonitor Monitor);
    private sealed record Proposal(PlacementCandidate Candidate, double Left, double Top);

    public SmartPlacementService(DesktopTopology topology, double gapDip = 16, double minimumWidthDip = 64, double minimumHeightDip = 48)
    {
        this.topology = topology ?? throw new ArgumentNullException(nameof(topology));
        if (!double.IsFinite(gapDip) || gapDip < 0 || !double.IsFinite(minimumWidthDip) || minimumWidthDip <= 0 ||
            !double.IsFinite(minimumHeightDip) || minimumHeightDip <= 0) throw new ArgumentOutOfRangeException(nameof(gapDip), "Placement policy must be finite and positive (gap may be zero).");
        this.gapDip = gapDip; this.minimumWidthDip = minimumWidthDip; this.minimumHeightDip = minimumHeightDip;
    }
    public IReadOnlyList<PlacementCandidate> Evaluate(WorkspaceSession session, VirtualSize requestedSize) => EvaluateDetailed(session, requestedSize).Candidates;

    /// <summary>Reports the actual global proposal budget; it includes rejected and duplicate geometric attempts.</summary>
    public SmartPlacementEvaluation EvaluateDetailed(WorkspaceSession session, VirtualSize requestedSize)
    {
        ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(requestedSize);
        var normalCamera = new CameraState(session.Camera.Fallback.Position, 1);
        var obstacles = new List<ScreenRect>();
        foreach (var placement in session.Windows.Where(window => window.State != SavedWindowState.Minimized))
        {
            ScreenRect? bounds = null;
            if (placement.PinState is { } pin)
            {
                try { bounds = new(pin.Position, new(placement.Bounds.Size.Width, placement.Bounds.Size.Height)); }
                catch (ArgumentException) { /* A nonrepresentable model cannot occupy a physical work-area rectangle. */ }
            }
            else CoordinateTransform.TryWorldRectToScreen(placement.Bounds, normalCamera, new(0, 0), out bounds);
            if (bounds is not null) obstacles.Add(bounds);
        }
        var regions = topology.Monitors.OrderByDescending(monitor => monitor.IsPrimary).ThenBy(monitor => monitor.RuntimeId, StringComparer.Ordinal)
            .Select(monitor => MakeRegion(monitor, requestedSize)).Where(region => region is not null).Cast<Region>().ToArray();
        if (regions.Length == 0) return new(Array.AsReadOnly(Array.Empty<PlacementCandidate>()), 0);
        var target = regions[0].WorkArea;
        var targetX = target.Left + target.Size.Width / 2;
        var targetY = target.Top + target.Size.Height / 2;
        var enumerators = regions.Select(region => Origins(region, obstacles).GetEnumerator()).ToArray();
        var finished = new bool[enumerators.Length];
        var unfinished = enumerators.Length;
        var unique = new HashSet<(double Left, double Top, double Width, double Height)>();
        var proposals = new List<Proposal>();
        var tested = 0;
        try
        {
            while (tested < MaximumCandidates && unfinished > 0)
            {
                // Give every monitor one proposal per round before expanding crowded primary candidates.
                for (var index = 0; index < regions.Length && tested < MaximumCandidates; index++)
                {
                    if (finished[index]) continue;
                    var iterator = enumerators[index];
                    if (!iterator.MoveNext()) { finished[index] = true; unfinished--; continue; }
                    tested++;
                    var region = regions[index]; var (left, top) = iterator.Current;
                    if (!unique.Add((left, top, region.Width, region.Height)) ||
                        !TryWorldBounds(left, top, region.Width, region.Height, normalCamera, out var world)) continue;
                    var area = region.Width * region.Height;
                    var overlap = obstacles.Sum(obstacle => IntersectionArea(left, top, region.Width, region.Height, obstacle));
                    var source = region.Fits && overlap == 0 ? PlacementSource.SmartPlacement : PlacementSource.SafeFallback;
                    var dx = left + region.Width / 2 - targetX; var dy = top + region.Height / 2 - targetY;
                    var score = -Math.Min(overlap / area, 1) * 1_000_000 - Math.Sqrt(dx * dx + dy * dy);
                    proposals.Add(new(new(world!, source, score), left, top));
                }
            }
        }
        finally { foreach (var iterator in enumerators) iterator.Dispose(); }
        var ordered = proposals.OrderBy(proposal => proposal.Candidate.Source).ThenByDescending(proposal => proposal.Candidate.Score)
            .ThenBy(proposal => proposal.Left).ThenBy(proposal => proposal.Top).ThenBy(proposal => proposal.Candidate.Bounds.Size.Width)
            .ThenBy(proposal => proposal.Candidate.Bounds.Size.Height).Take(MaximumResults).Select(proposal => proposal.Candidate).ToArray();
        return new(Array.AsReadOnly(ordered), tested);
    }

    private Region? MakeRegion(ProjectionMonitor monitor, VirtualSize requested)
    {
        var width = Math.Max(requested.Width, minimumWidthDip * (monitor.Dpi?.ScaleX ?? 1));
        var height = Math.Max(requested.Height, minimumHeightDip * (monitor.Dpi?.ScaleY ?? 1));
        var gapX = gapDip * (monitor.Dpi?.ScaleX ?? 1); var gapY = gapDip * (monitor.Dpi?.ScaleY ?? 1);
        if (!double.IsFinite(width) || !double.IsFinite(height) || width > 60000 || height > 60000 ||
            !double.IsFinite(gapX) || !double.IsFinite(gapY)) return null;
        var left = Math.Max(monitor.WorkArea.Left, -30000); var top = Math.Max(monitor.WorkArea.Top, -30000);
        var right = Math.Min(monitor.WorkArea.Right, 30000); var bottom = Math.Min(monitor.WorkArea.Bottom, 30000);
        if (!(right > left && bottom > top)) return null;
        var work = new ScreenRect(new(left, top), new(right - left, bottom - top));
        return new(work, width, height, gapX, gapY, width <= work.Size.Width && height <= work.Size.Height, monitor);
    }

    private static IEnumerable<(double X, double Y)> Origins(Region region, IReadOnlyList<ScreenRect> obstacles)
    {
        var work = region.WorkArea; var width = region.Width; var height = region.Height;
        if (!region.Fits)
        {
            // Preserve oversized native dimensions, placing its title corner in a reachable work area.
            yield return (work.Left + Math.Min(region.GapX, work.Size.Width / 4), work.Top + Math.Min(region.GapY, work.Size.Height / 4));
            yield break;
        }
        var marginX = width + 2 * region.GapX <= work.Size.Width ? region.GapX : 0;
        var marginY = height + 2 * region.GapY <= work.Size.Height ? region.GapY : 0;
        var minX = work.Left + marginX; var maxX = work.Right - marginX - width;
        var minY = work.Top + marginY; var maxY = work.Bottom - marginY - height;
        var centerX = work.Left + (work.Size.Width - width) / 2; var centerY = work.Top + (work.Size.Height - height) / 2;
        yield return (centerX, centerY);
        foreach (var point in new[] { (minX, minY), (maxX, minY), (minX, maxY), (maxX, maxY), (minX, centerY), (maxX, centerY), (centerX, minY), (centerX, maxY) }) yield return point;
        var nearby = obstacles.Where(work.Intersects)
            .OrderBy(obstacle => Math.Abs(obstacle.Left + obstacle.Size.Width / 2 - (work.Left + work.Size.Width / 2))
                + Math.Abs(obstacle.Top + obstacle.Size.Height / 2 - (work.Top + work.Size.Height / 2)))
            .ThenBy(obstacle => obstacle.Left).ThenBy(obstacle => obstacle.Top).ThenBy(obstacle => obstacle.Size.Width).ThenBy(obstacle => obstacle.Size.Height).Take(64);
        foreach (var obstacle in nearby)
        {
            var ox = obstacle.Left + (obstacle.Size.Width - width) / 2; var oy = obstacle.Top + (obstacle.Size.Height - height) / 2;
            var right = obstacle.Right + region.GapX; var left = obstacle.Left - region.GapX - width;
            var below = obstacle.Bottom + region.GapY; var above = obstacle.Top - region.GapY - height;
            foreach (var point in new[] { (right, oy), (left, oy), (ox, below), (ox, above),
                (right, obstacle.Top), (right, obstacle.Bottom - height), (left, obstacle.Top), (left, obstacle.Bottom - height),
                (obstacle.Left, below), (obstacle.Right - width, below), (obstacle.Left, above), (obstacle.Right - width, above) })
                yield return (Math.Clamp(point.Item1, minX, maxX), Math.Clamp(point.Item2, minY, maxY));
        }
    }

    private static double IntersectionArea(double left, double top, double width, double height, ScreenRect obstacle) =>
        Math.Max(0, Math.Min(left + width, obstacle.Right) - Math.Max(left, obstacle.Left)) *
        Math.Max(0, Math.Min(top + height, obstacle.Bottom) - Math.Max(top, obstacle.Top));

    private static bool TryWorldBounds(double left, double top, double width, double height, CameraState camera, out VirtualRect? world)
    {
        world = null;
        if (!double.IsFinite(left) || !double.IsFinite(top) || left < -30000 || top < -30000 || left + width > 30000 || top + height > 30000) return false;
        var screen = new ScreenRect(new(left, top), new(width, height));
        if (!CoordinateTransform.TryScreenRectToWorld(screen, camera, new(0, 0), out var candidate) || !PlacementResolver.ValidPreferred(candidate!) ||
            !CoordinateTransform.TryWorldRectToScreen(candidate!, camera, new(0, 0), out var projected)) return false;
        if (!SameEdge(screen.Left, projected!.Left) || !SameEdge(screen.Top, projected.Top) || !SameEdge(screen.Right, projected.Right) || !SameEdge(screen.Bottom, projected.Bottom)) return false;
        world = candidate; return true;
    }

    private static bool SameEdge(double before, double after) => Math.Abs(before - after) <= 1e-7 &&
        Math.Round(before, MidpointRounding.AwayFromZero) == Math.Round(after, MidpointRounding.AwayFromZero);
}
