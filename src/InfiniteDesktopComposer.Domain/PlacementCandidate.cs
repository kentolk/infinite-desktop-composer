namespace InfiniteDesktopComposer.Domain;

/// <summary>Resolution order is Restored, UserRule, SmartPlacement, then SafeFallback.</summary>
public enum PlacementSource { Restored, UserRule, SmartPlacement, SafeFallback }

/// <summary>A geometry proposal only; does not move or park a native window. Higher score is better within one source.</summary>
public sealed record PlacementCandidate
{
    public PlacementCandidate(VirtualRect bounds, PlacementSource source, double score)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        Bounds = bounds;
        Source = Guard.Defined(source, nameof(source));
        Score = Guard.Finite(score, nameof(score));
    }
    public VirtualRect Bounds { get; }
    public PlacementSource Source { get; }
    public double Score { get; }
}
