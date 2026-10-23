namespace InfiniteDesktopComposer.Domain;

/// <summary>Physical pixels in Windows virtual-desktop coordinates, with the OS origin; negatives are valid.</summary>
public sealed record ScreenPoint
{
    public ScreenPoint(double x, double y)
    {
        X = Guard.Finite(x, nameof(x));
        Y = Guard.Finite(y, nameof(y));
    }
    public double X { get; }
    public double Y { get; }
}

/// <summary>A single window's fixed screen position, independent of its process and other workspaces.</summary>
public sealed record PinState
{
    public PinState(ScreenPoint position, string? monitorId = null)
    {
        ArgumentNullException.ThrowIfNull(position);
        Position = position;
        MonitorId = Guard.OptionalText(monitorId, nameof(monitorId));
    }
    public ScreenPoint Position { get; }

    /// <summary>Optional opaque stable device identity supplied by a monitor adapter, never a list index.</summary>
    public string? MonitorId { get; }
}
