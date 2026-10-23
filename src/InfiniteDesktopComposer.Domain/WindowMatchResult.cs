namespace InfiniteDesktopComposer.Domain;

public enum WindowMatchStatus { NotFound, Unique, Ambiguous }

/// <summary>Candidate tokens refer to an Application runtime snapshot. They are not saved window identity or HWND.</summary>
public sealed class WindowMatchResult
{
    private WindowMatchResult(Guid[] candidateWindowIds)
    {
        CandidateWindowIds = Array.AsReadOnly(candidateWindowIds);
        Status = candidateWindowIds.Length switch
        {
            0 => WindowMatchStatus.NotFound,
            1 => WindowMatchStatus.Unique,
            _ => WindowMatchStatus.Ambiguous
        };
        UniqueWindowId = candidateWindowIds.Length == 1 ? candidateWindowIds[0] : null;
    }

    public WindowMatchStatus Status { get; }
    public IReadOnlyList<Guid> CandidateWindowIds { get; }
    public Guid? UniqueWindowId { get; }

    public static WindowMatchResult FromCandidates(IEnumerable<Guid> candidateWindowIds)
    {
        ArgumentNullException.ThrowIfNull(candidateWindowIds);
        var snapshot = candidateWindowIds.Select(id => Guard.Id(id, nameof(candidateWindowIds))).Distinct().ToArray();
        return new(snapshot);
    }
}
