using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Motion;

/// <summary>Physical screen-pixel velocity per millisecond.</summary>
public sealed record PanVelocity
{
    private const double MaximumSpeed = 8;

    public PanVelocity(double x, double y)
    {
        if (!double.IsFinite(x)) throw new ArgumentOutOfRangeException(nameof(x), "Velocity must be finite.");
        if (!double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(y), "Velocity must be finite.");
        (X, Y) = (x, y);
    }

    public double X { get; }
    public double Y { get; }

    internal PanVelocity Capped()
    {
        // Normalize before measuring length so large finite components cannot overflow when squared.
        var scale = Math.Max(Math.Abs(X), Math.Abs(Y));
        if (scale == 0) return this;
        var normalizedX = X / scale;
        var normalizedY = Y / scale;
        var normalizedLength = Math.Sqrt(normalizedX * normalizedX + normalizedY * normalizedY);
        if (scale <= MaximumSpeed / normalizedLength) return this;
        return new(normalizedX * (MaximumSpeed / normalizedLength), normalizedY * (MaximumSpeed / normalizedLength));
    }
}

/// <summary>Estimates release velocity from up to fifteen distinct samples in the last hundred milliseconds.</summary>
public sealed class PanVelocityTracker
{
    private const int MaximumSamples = 15;
    private const double HistoryMilliseconds = 100;
    private const double MinimumDurationMilliseconds = 8;
    private readonly List<Sample> samples = new(MaximumSamples);

    /// <summary>Invalid or backward input clears the estimator. Equal timestamps replace the latest position.</summary>
    public bool Record(ScreenPoint position, double timestampMilliseconds)
    {
        if (position is null || !double.IsFinite(timestampMilliseconds)
            || samples.Count > 0 && timestampMilliseconds < samples[^1].TimestampMilliseconds)
        {
            Reset();
            return false;
        }

        var sample = new Sample(position, timestampMilliseconds);
        if (samples.Count > 0 && timestampMilliseconds == samples[^1].TimestampMilliseconds)
            samples[^1] = sample;
        else
        {
            if (samples.Count == MaximumSamples) samples.RemoveAt(0);
            samples.Add(sample);
        }

        while (samples.Count > 1 && timestampMilliseconds - samples[0].TimestampMilliseconds > HistoryMilliseconds)
            samples.RemoveAt(0);
        return true;
    }

    public void Reset() => samples.Clear();

    /// <summary>Includes the release position and consumes all history whether estimation succeeds or fails.</summary>
    public bool TryRelease(ScreenPoint position, double timestampMilliseconds, out PanVelocity? velocity)
    {
        velocity = null;
        if (!Record(position, timestampMilliseconds)) return false;
        if (samples.Count < 2)
        {
            Reset();
            return false;
        }

        var first = samples[0];
        var last = samples[^1];
        Reset();
        var duration = last.TimestampMilliseconds - first.TimestampMilliseconds;
        if (!double.IsFinite(duration) || duration < MinimumDurationMilliseconds) return false;

        var x = (last.Position.X - first.Position.X) / duration;
        var y = (last.Position.Y - first.Position.Y) / duration;
        if (!double.IsFinite(x) || !double.IsFinite(y) || x == 0 && y == 0) return false;

        velocity = new PanVelocity(x, y).Capped();
        return true;
    }

    private readonly record struct Sample(ScreenPoint Position, double TimestampMilliseconds);
}
