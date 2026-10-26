namespace InfiniteDesktopComposer.Application.Control;

/// <summary>Validated physical motion preferences, independent of desktop and native APIs.</summary>
public sealed record InertiaSettings
{
    public InertiaSettings(bool enabled = true, double retentionPerFrame = .92, double stopSpeed = .02)
    {
        if (!double.IsFinite(retentionPerFrame) || retentionPerFrame is < .5 or > .99)
            throw new ArgumentOutOfRangeException(nameof(retentionPerFrame), "Retention must be between 0.5 and 0.99.");
        if (!double.IsFinite(stopSpeed) || stopSpeed is < .001 or > 1)
            throw new ArgumentOutOfRangeException(nameof(stopSpeed), "Stop speed must be between 0.001 and 1 pixels per millisecond.");
        (Enabled, RetentionPerFrame, StopSpeed) = (enabled, retentionPerFrame, stopSpeed);
    }
    public bool Enabled { get; }
    public double RetentionPerFrame { get; }
    public double StopSpeed { get; }
    public static InertiaSettings Default { get; } = new();
}
