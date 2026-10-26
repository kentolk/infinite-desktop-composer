using InfiniteDesktopComposer.Application.Control;

namespace InfiniteDesktopComposer.Application.Persistence;

public sealed record HudPreferences
{
    public HudPreferences(bool enabled = true, string? monitorId = null, TimeSpan? visibleFor = null, TimeSpan? fadeDuration = null)
    {
        if (monitorId is not null && (string.IsNullOrWhiteSpace(monitorId) || monitorId.Length > 1024))
            throw new ArgumentException("A monitor identity must contain 1 to 1024 characters.", nameof(monitorId));
        var delay = visibleFor ?? TimeSpan.FromSeconds(2);
        var fade = fadeDuration ?? TimeSpan.FromMilliseconds(900);
        if (delay < TimeSpan.Zero || delay > TimeSpan.FromSeconds(60)) throw new ArgumentOutOfRangeException(nameof(visibleFor));
        if (fade < TimeSpan.Zero || fade > TimeSpan.FromSeconds(10)) throw new ArgumentOutOfRangeException(nameof(fadeDuration));
        (Enabled, MonitorId, VisibleFor, FadeDuration) = (enabled, monitorId, delay, fade);
    }
    public bool Enabled { get; }
    public string? MonitorId { get; }
    public TimeSpan VisibleFor { get; }
    public TimeSpan FadeDuration { get; }
    public static HudPreferences Default { get; } = new();
}

public sealed record DesktopPreferences
{
    public DesktopPreferences(HudPreferences? hud = null, InertiaSettings? inertia = null,
        IEnumerable<string>? excludedProcessNames = null, IEnumerable<string>? excludedClassNames = null,
        bool startWithWindows = false, bool startInputOnLaunch = false)
    {
        Hud = hud ?? HudPreferences.Default;
        Inertia = inertia ?? InertiaSettings.Default;
        ExcludedProcessNames = CopyExclusions(excludedProcessNames, nameof(excludedProcessNames));
        ExcludedClassNames = CopyExclusions(excludedClassNames, nameof(excludedClassNames));
        (StartWithWindows, StartInputOnLaunch) = (startWithWindows, startInputOnLaunch);
    }
    public HudPreferences Hud { get; }
    public InertiaSettings Inertia { get; }
    public IReadOnlyList<string> ExcludedProcessNames { get; }
    public IReadOnlyList<string> ExcludedClassNames { get; }
    public bool StartWithWindows { get; }
    public bool StartInputOnLaunch { get; }
    public static DesktopPreferences Default { get; } = new();

    private static IReadOnlyList<string> CopyExclusions(IEnumerable<string>? values, string parameter)
    {
        var copy = new List<string>();
        foreach (var value in values ?? [])
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(char.IsControl))
                throw new ArgumentException("Exclusions must contain 1 to 512 non-control characters.", parameter);
            if (!copy.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase)) copy.Add(value.Trim());
            if (copy.Count > 256) throw new ArgumentException("At most 256 exclusions are supported.", parameter);
        }
        return Array.AsReadOnly(copy.ToArray());
    }
}
