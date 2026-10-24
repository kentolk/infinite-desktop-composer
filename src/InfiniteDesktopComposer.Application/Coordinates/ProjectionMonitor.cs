using InfiniteDesktopComposer.Domain.Coordinates;
namespace InfiniteDesktopComposer.Application.Coordinates;

public sealed record ProjectionMonitor
{
    public ProjectionMonitor(string runtimeId, ScreenRect bounds, ScreenRect workArea, bool isPrimary = false, DpiScale? dpi = null, string? persistentId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeId);
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(workArea);
        if (persistentId is not null) ArgumentException.ThrowIfNullOrWhiteSpace(persistentId);
        if (workArea.Left < bounds.Left || workArea.Top < bounds.Top || workArea.Right > bounds.Right || workArea.Bottom > bounds.Bottom)
            throw new ArgumentException("Work area must be contained in monitor bounds.", nameof(workArea));
        RuntimeId = runtimeId;
        Bounds = bounds;
        WorkArea = workArea;
        IsPrimary = isPrimary;
        Dpi = dpi;
        PersistentId = persistentId;
    }

    public string RuntimeId { get; }
    public ScreenRect Bounds { get; }
    public ScreenRect WorkArea { get; }
    public bool IsPrimary { get; }
    public DpiScale? Dpi { get; }
    public string? PersistentId { get; }
}
