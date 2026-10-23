using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application;

/// <summary>Pure matching over a supplied runtime snapshot. Does not enumerate HWNDs or launch applications.</summary>
public interface IWindowMatchingService
{
    /// <summary>
    /// Returns runtime tokens from this snapshot; multiple distinct candidates remain Ambiguous.
    /// TitlePattern is a culture-invariant regex and must be evaluated with a finite timeout.
    /// </summary>
    WindowMatchResult Match(WindowMatchRule rule, IReadOnlyCollection<RuntimeWindow> windows);
}
