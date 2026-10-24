namespace InfiniteDesktopComposer.Domain.Coordinates;

/// <summary>A positive physical-pixel extent.</summary>
public sealed record ScreenSize
{
    public ScreenSize(double width, double height)
    {
        Width = Guard.Positive(width, nameof(width));
        Height = Guard.Positive(height, nameof(height));
    }
    public double Width { get; }
    public double Height { get; }
}

/// <summary>A nondegenerate rectangle in the OS physical virtual-desktop plane.</summary>
public sealed record ScreenRect
{
    public ScreenRect(ScreenPoint position, ScreenSize size)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(size);
        if (!CoordinateMath.HasEdges(position.X, position.Y, size.Width, size.Height))
            throw new ArgumentOutOfRangeException(nameof(size), "Derived edges must be finite and strictly increasing.");
        Position = position;
        Size = size;
    }
    public ScreenPoint Position { get; }
    public ScreenSize Size { get; }
    public double Left => Position.X;
    public double Top => Position.Y;
    public double Right => Left + Size.Width;
    public double Bottom => Top + Size.Height;
    public bool Intersects(ScreenRect other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
    }
}

/// <summary>A point local to a UI origin, never a global mixed-DPI position.</summary>
public sealed record DipPoint
{
    public DipPoint(double x, double y)
    {
        X = Guard.Finite(x, nameof(x));
        Y = Guard.Finite(y, nameof(y));
    }
    public double X { get; }
    public double Y { get; }
}

public sealed record DpiScale
{
    public DpiScale(double dpiX, double dpiY)
    {
        DpiX = Guard.Positive(dpiX, nameof(dpiX));
        DpiY = Guard.Positive(dpiY, nameof(dpiY));
        ScaleX = Guard.Positive(dpiX / 96, nameof(dpiX));
        ScaleY = Guard.Positive(dpiY / 96, nameof(dpiY));
    }
    public double DpiX { get; }
    public double DpiY { get; }
    public double ScaleX { get; }
    public double ScaleY { get; }
}

/// <summary>Pure world/physical-pixel transforms; callers choose the camera zoom.</summary>
public static class CoordinateTransform
{
    public static bool TryWorldToScreen(VirtualPoint world, CameraState camera, ScreenPoint screenOrigin, out ScreenPoint? screen)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(screenOrigin);
        screen = null;
        if (!CoordinateMath.TryScale(world.X - camera.Position.X, camera.Zoom, false, out var x) ||
            !CoordinateMath.TryScale(world.Y - camera.Position.Y, camera.Zoom, false, out var y)) return false;
        x += screenOrigin.X;
        y += screenOrigin.Y;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        screen = new(x, y);
        return true;
    }

    public static bool TryScreenToWorld(ScreenPoint screen, CameraState camera, ScreenPoint screenOrigin, out VirtualPoint? world)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(screenOrigin);
        world = null;
        if (!CoordinateMath.TryScale(screen.X - screenOrigin.X, camera.Zoom, true, out var x) ||
            !CoordinateMath.TryScale(screen.Y - screenOrigin.Y, camera.Zoom, true, out var y)) return false;
        x += camera.Position.X;
        y += camera.Position.Y;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        world = new(x, y);
        return true;
    }

    public static bool TryWorldRectToScreen(VirtualRect world, CameraState camera, ScreenPoint screenOrigin, out ScreenRect? screen)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(screenOrigin);
        screen = null;
        // Cancel the origin first: computing world right/bottom could lose a small local extent.
        if (!TryWorldToScreen(world.Position, camera, screenOrigin, out var position) ||
            !CoordinateMath.TryScale(world.Size.Width, camera.Zoom, false, out var width) ||
            !CoordinateMath.TryScale(world.Size.Height, camera.Zoom, false, out var height) ||
            !CoordinateMath.HasEdges(position!.X, position.Y, width, height)) return false;
        screen = new(position, new(width, height));
        return true;
    }

    public static bool TryScreenRectToWorld(ScreenRect screen, CameraState camera, ScreenPoint screenOrigin, out VirtualRect? world)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(screenOrigin);
        world = null;
        if (!TryScreenToWorld(screen.Position, camera, screenOrigin, out var position) ||
            !CoordinateMath.TryScale(screen.Size.Width, camera.Zoom, true, out var width) ||
            !CoordinateMath.TryScale(screen.Size.Height, camera.Zoom, true, out var height) ||
            !CoordinateMath.HasEdges(position!.X, position.Y, width, height)) return false;
        world = new(position, new(width, height));
        return true;
    }
}

public static class DpiTransform
{
    public static bool TryToDip(ScreenPoint pixels, ScreenPoint pixelOrigin, DpiScale dpi, out DipPoint? dip)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentNullException.ThrowIfNull(pixelOrigin);
        ArgumentNullException.ThrowIfNull(dpi);
        dip = null;
        if (!CoordinateMath.TryScale(pixels.X - pixelOrigin.X, dpi.ScaleX, true, out var x) ||
            !CoordinateMath.TryScale(pixels.Y - pixelOrigin.Y, dpi.ScaleY, true, out var y)) return false;
        dip = new(x, y);
        return true;
    }

    public static bool TryToPixels(DipPoint dip, ScreenPoint pixelOrigin, DpiScale dpi, out ScreenPoint? pixels)
    {
        ArgumentNullException.ThrowIfNull(dip);
        ArgumentNullException.ThrowIfNull(pixelOrigin);
        ArgumentNullException.ThrowIfNull(dpi);
        pixels = null;
        if (!CoordinateMath.TryScale(dip.X, dpi.ScaleX, false, out var x) ||
            !CoordinateMath.TryScale(dip.Y, dpi.ScaleY, false, out var y)) return false;
        x += pixelOrigin.X;
        y += pixelOrigin.Y;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        pixels = new(x, y);
        return true;
    }
}

internal static class CoordinateMath
{
    internal static bool TryScale(double value, double scale, bool divide, out double result)
    {
        result = divide ? value / scale : value * scale;
        return double.IsFinite(value) && double.IsFinite(result) && (value == 0 || result != 0);
    }

    internal static bool HasEdges(double x, double y, double width, double height) =>
        double.IsFinite(width) && width > 0 && double.IsFinite(height) && height > 0 &&
        double.IsFinite(x + width) && x + width > x &&
        double.IsFinite(y + height) && y + height > y;
}
