namespace InfiniteDesktopComposer.Application.Diagnostics;

public enum WindowExclusionReason
{
    OwnProcess, System, Hidden, Cloaked, UnknownCloaking, OwnedOrDialog, ToolWindow, NoActivate,
    Disabled, ChildWindow, Protected, UnknownProtection, Restricted, HigherIntegrity,
    UnknownIntegrity, Excluded, InvalidGeometry, Unavailable
}

/// <summary>Candidacy is only a possible future management target; it does not prove movability.</summary>
public sealed class WindowDecision
{
    public WindowDecision(bool isCandidate, IEnumerable<WindowExclusionReason> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        IsCandidate = isCandidate;
        Reasons = Array.AsReadOnly(reasons.ToArray());
    }

    public bool IsCandidate { get; }
    public IReadOnlyList<WindowExclusionReason> Reasons { get; }
}
