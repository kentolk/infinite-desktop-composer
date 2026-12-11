using InfiniteDesktopComposer.Domain;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace InfiniteDesktopComposer.Application.Restoration;

public sealed class WindowMatchIndeterminateException(string message) : InvalidOperationException(message);

public sealed class WindowMatchingService : IWindowMatchingService
{
    public const string UnknownProcessName = "<unknown>";
    private const int MaximumCachedTitlePatterns = 256;
    private static readonly ConcurrentDictionary<string, Regex> TitlePatternCache = new(StringComparer.Ordinal);

    public WindowMatchResult Match(WindowMatchRule rule, IReadOnlyCollection<RuntimeWindow> windows)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(windows);
        var unique = new Dictionary<Guid, RuntimeWindow>();
        foreach (var window in windows)
        {
            if (window is null) throw new ArgumentException("Discovery contains a null window.", nameof(windows));
            if (unique.TryGetValue(window.RuntimeId, out var prior) && prior != window)
                throw new ArgumentException("One runtime token describes conflicting windows.", nameof(windows));
            unique[window.RuntimeId] = window;
        }
        var title = rule.TitlePattern is null ? null : CachedTitlePattern(rule.TitlePattern);
        var matches = new List<Guid>();
        var uncertain = 0;
        foreach (var window in unique.Values)
        {
            var missing = window.ProcessName == UnknownProcessName;
            if (!missing && !string.Equals(rule.ProcessName, window.ProcessName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!MatchesOptional(rule.ExecutablePath, window.ExecutablePath, true, ref missing, normalizePath: true) ||
                !MatchesOptional(rule.WindowClass, window.WindowClass, true, ref missing) ||
                !MatchesOptional(rule.AdditionalIdentity, window.AdditionalIdentity, false, ref missing)) continue;
            // A timeout propagates. It is not evidence that the window does not exist.
            if (title is not null)
            {
                if (!window.IsTitleKnown) missing = true;
                else if (!title.IsMatch(window.Title)) continue;
            }
            if (missing) uncertain++;
            else matches.Add(window.RuntimeId);
        }
        if (uncertain > 0) throw new WindowMatchIndeterminateException($"Matching metadata is incomplete for {uncertain} plausible window(s).");
        return WindowMatchResult.FromCandidates(matches);
    }

    // The same title pattern repeats for every window of a rule and every restore pass;
    // compiling it thousands of times per restore is waste. The cache is bounded.
    private static Regex CachedTitlePattern(string pattern)
    {
        if (TitlePatternCache.Count >= MaximumCachedTitlePatterns) TitlePatternCache.Clear();
        return TitlePatternCache.GetOrAdd(pattern, static value => new Regex(value, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)));
    }

    private static bool MatchesOptional(string? requested, string? observed, bool ignoreCase, ref bool missing, bool normalizePath = false)
    {
        if (requested is null) return true;
        if (observed is null) { missing = true; return true; }
        return string.Equals(normalizePath ? requested.Replace('/', '\\') : requested,
            normalizePath ? observed.Replace('/', '\\') : observed, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
