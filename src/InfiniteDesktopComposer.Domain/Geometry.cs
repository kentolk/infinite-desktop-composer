namespace InfiniteDesktopComposer.Domain;

/// <summary>A world position; one world unit is one physical pixel at normal camera scale.</summary>
public sealed record VirtualPoint
{
    public VirtualPoint(double x, double y)
    {
        X = Guard.Finite(x, nameof(x));
        Y = Guard.Finite(y, nameof(y));
    }
    public double X { get; }
    public double Y { get; }
}

public sealed record VirtualSize
{
    public VirtualSize(double width, double height)
    {
        Width = Guard.Positive(width, nameof(width));
        Height = Guard.Positive(height, nameof(height));
    }
    public double Width { get; }
    public double Height { get; }
}

public sealed record VirtualRect
{
    public VirtualRect(VirtualPoint position, VirtualSize size)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(size);
        Position = position;
        Size = size;
    }
    public VirtualPoint Position { get; }
    public VirtualSize Size { get; }
}

public sealed record CameraState
{
    public CameraState(VirtualPoint position, double zoom)
    {
        ArgumentNullException.ThrowIfNull(position);
        Position = position;
        Zoom = Guard.Positive(zoom, nameof(zoom));
    }
    public VirtualPoint Position { get; }
    public double Zoom { get; }
}
