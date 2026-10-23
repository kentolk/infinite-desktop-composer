namespace InfiniteDesktopComposer.Application.Diagnostics;

/// <summary>Raw screen pixels. Negative coordinates are valid; extents use 64-bit arithmetic.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public long Width => (long)Right - Left;
    public long Height => (long)Bottom - Top;
    public bool IsUsable => Width > 0 && Height > 0;

    public bool Intersects(PixelRect other) => IsUsable && other.IsUsable
        && Left < other.Right && Right > other.Left
        && Top < other.Bottom && Bottom > other.Top;
}
