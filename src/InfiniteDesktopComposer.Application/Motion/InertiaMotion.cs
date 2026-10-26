using InfiniteDesktopComposer.Application.Control;

namespace InfiniteDesktopComposer.Application.Motion;

/// <summary>Cumulative physical screen displacement from the release point.</summary>
public sealed record InertiaFrame
{
    public InertiaFrame(double offsetX, double offsetY, bool stopped)
    {
        if (!double.IsFinite(offsetX)) throw new ArgumentOutOfRangeException(nameof(offsetX), "Offset must be finite.");
        if (!double.IsFinite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetY), "Offset must be finite.");
        (OffsetX, OffsetY, Stopped) = (offsetX, offsetY, stopped);
    }

    public double OffsetX { get; }
    public double OffsetY { get; }
    public bool Stopped { get; }
}

/// <summary>Analytic exponential motion. Timestamps are absolute monotonic milliseconds; offsets retain fractions.</summary>
public sealed class InertiaMotion
{
    private readonly double stopSpeed;
    private const double MaximumStepMilliseconds = 60;
    private const double MaximumGapMilliseconds = 250;
    private readonly double decayRate;
    private readonly PanVelocity initialVelocity;
    private readonly double stopTimeX;
    private readonly double stopTimeY;
    private double lastTimestampMilliseconds;
    private double elapsedMilliseconds;
    private double offsetX;
    private double offsetY;
    private bool stoppedByGap;

    public InertiaMotion(PanVelocity velocity, double startedAtMilliseconds, InertiaSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(velocity);
        if (!double.IsFinite(startedAtMilliseconds))
            throw new ArgumentOutOfRangeException(nameof(startedAtMilliseconds), "Start time must be finite.");

        settings ??= InertiaSettings.Default;
        stopSpeed = settings.StopSpeed;
        decayRate = -Math.Log(settings.RetentionPerFrame) / (1000.0 / 60);
        initialVelocity = settings.Enabled ? velocity.Capped() : new(0, 0);
        lastTimestampMilliseconds = startedAtMilliseconds;
        stopTimeX = StopTime(initialVelocity.X);
        stopTimeY = StopTime(initialVelocity.Y);
    }

    public bool IsActive => !stoppedByGap && elapsedMilliseconds < Math.Max(stopTimeX, stopTimeY);

    /// <summary>Rejects invalid or nonincreasing time without mutation. Excessive gaps stop without further movement.</summary>
    public bool TryAdvance(double timestampMilliseconds, out InertiaFrame? frame)
    {
        frame = null;
        if (!IsActive || !double.IsFinite(timestampMilliseconds) || timestampMilliseconds <= lastTimestampMilliseconds)
            return false;

        var gap = timestampMilliseconds - lastTimestampMilliseconds;
        lastTimestampMilliseconds = timestampMilliseconds;
        if (gap > MaximumGapMilliseconds)
            stoppedByGap = true;
        else
        {
            elapsedMilliseconds += Math.Min(gap, MaximumStepMilliseconds);
            offsetX = Offset(initialVelocity.X, stopTimeX);
            offsetY = Offset(initialVelocity.Y, stopTimeY);
        }

        frame = new(offsetX, offsetY, !IsActive);
        return true;
    }

    private double StopTime(double velocity) => Math.Abs(velocity) <= stopSpeed
        ? 0 : Math.Log(Math.Abs(velocity) / stopSpeed) / decayRate;

    private double Offset(double velocity, double stopTime)
    {
        if (stopTime == 0) return 0;
        // Integrate only to this axis's exact stop time, rather than drifting an extra frame below the threshold.
        if (elapsedMilliseconds >= stopTime)
            return Math.CopySign((Math.Abs(velocity) - stopSpeed) / decayRate, velocity);
        return velocity * (1 - Math.Exp(-decayRate * elapsedMilliseconds)) / decayRate;
    }
}
