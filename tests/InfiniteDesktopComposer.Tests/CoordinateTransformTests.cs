using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class CoordinateTransformTests
{
    [Theory]
    [InlineData(1)] [InlineData(.75)] [InlineData(2)]
    public void PointsRoundTripUsingExplicitOrigin(double zoom)
    {
        var camera = new CameraState(new(-400, 800), zoom);
        var origin = new ScreenPoint(-1920, 100);
        var point = new VirtualPoint(-200, 700);
        Assert.True(CoordinateTransform.TryWorldToScreen(point, camera, origin, out var screen));
        Assert.Equal(-1920 + 200 * zoom, screen!.X);
        Assert.Equal(100 - 100 * zoom, screen.Y);
        Assert.True(CoordinateTransform.TryScreenToWorld(screen, camera, origin, out var roundTrip));
        Assert.Equal(point, roundTrip);
    }

    [Fact]
    public void MovingCameraRightMovesProjectionLeft()
    {
        Assert.True(CoordinateTransform.TryWorldToScreen(new(500, 50), new(new(200, 0), 1), new(0, 0), out var result));
        Assert.Equal(new ScreenPoint(300, 50), result);
    }

    [Theory]
    [InlineData(1)] [InlineData(.75)] [InlineData(2)]
    public void RectanglesScaleLocalSizeAndRoundTrip(double zoom)
    {
        var rect = new VirtualRect(new(-20, 50), new(120, 80));
        var camera = new CameraState(new(-50, 100), zoom);
        var origin = new ScreenPoint(-300, 40);
        Assert.True(CoordinateTransform.TryWorldRectToScreen(rect, camera, origin, out var projected));
        Assert.Equal(-300 + 30 * zoom, projected!.Left);
        Assert.Equal(40 - 50 * zoom, projected.Top);
        Assert.Equal(120 * zoom, projected.Size.Width);
        Assert.Equal(projected.Left + 120 * zoom, projected.Right);
        Assert.Equal(projected.Top + 80 * zoom, projected.Bottom);
        Assert.True(CoordinateTransform.TryScreenRectToWorld(projected, camera, origin, out var roundTrip));
        Assert.Equal(rect, roundTrip);
    }

    [Fact]
    public void HugeWorldCameraCancellationPrecedesLocalSize()
    {
        var huge = double.MaxValue;
        Assert.True(CoordinateTransform.TryWorldRectToScreen(new(new(huge, -huge), new(100, 50)), new(new(huge, -huge), 1), new(-20, 30), out var result));
        Assert.Equal(new ScreenPoint(-20, 30), result!.Position);
        Assert.Equal(80, result.Right);
        Assert.Equal(80, result.Bottom);
    }

    [Fact]
    public void OverflowAndDegenerateRectanglesFailWithoutOutput()
    {
        Assert.False(CoordinateTransform.TryWorldToScreen(new(double.MaxValue, 0), new(new(-double.MaxValue, 0), 1), new(0, 0), out var point));
        Assert.Null(point);
        Assert.False(CoordinateTransform.TryWorldRectToScreen(new(new(0, 0), new(double.MaxValue, 10)), new(new(0, 0), 2), new(0, 0), out var overflow));
        Assert.Null(overflow);
        Assert.False(CoordinateTransform.TryWorldRectToScreen(new(new(0, 0), new(double.Epsilon, 10)), new(new(0, 0), .5), new(0, 0), out var underflow));
        Assert.Null(underflow);
        Assert.False(CoordinateTransform.TryWorldRectToScreen(new(new(1e100, 0), new(1, 1)), new(new(0, 0), 1), new(0, 0), out var collapsed));
        Assert.Null(collapsed);
        Assert.False(CoordinateTransform.TryScreenRectToWorld(new(new(0, 0), new(10, 10)), new(new(double.MaxValue, 0), 1), new(0, 0), out var inverse));
        Assert.Null(inverse);
    }

    [Fact]
    public void InverseRejectsOverflowAndUnderflowSize()
    {
        Assert.False(CoordinateTransform.TryScreenToWorld(new(double.MaxValue, 0), new(new(0, 0), double.Epsilon), new(0, 0), out var point));
        Assert.Null(point);
        Assert.False(CoordinateTransform.TryScreenRectToWorld(new(new(0, 0), new(double.Epsilon, 1)), new(new(0, 0), 2), new(0, 0), out var rect));
        Assert.Null(rect);
    }

    [Fact]
    public void ScreenRectRequiresIncreasingFiniteEdgesAndPositiveAreaIntersection()
    {
        var rect = new ScreenRect(new(-100, -50), new(100, 50));
        Assert.False(rect.Intersects(new(new(0, -50), new(10, 10))));
        Assert.False(rect.Intersects(new(new(-100, 0), new(10, 10))));
        Assert.True(rect.Intersects(new(new(-1, -1), new(10, 10))));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenRect(new(double.MaxValue, 0), new(double.MaxValue, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenRect(new(1e100, 0), new(1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenSize(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenSize(1, double.NaN));
        Assert.Throws<ArgumentNullException>(() => rect.Intersects(null!));
        Assert.Throws<ArgumentNullException>(() => new ScreenRect(null!, new(1, 1)));
        Assert.Throws<ArgumentNullException>(() => new ScreenRect(new(0, 0), null!));
    }

    [Fact]
    public void PointScalingUnderflowAndOriginOverflowFailAtomically()
    {
        Assert.False(CoordinateTransform.TryWorldToScreen(new(double.Epsilon, 10), new(new(0, 0), .5), new(0, 0), out var tiny));
        Assert.Null(tiny);
        Assert.False(CoordinateTransform.TryScreenToWorld(new(double.Epsilon, 10), new(new(0, 0), 2), new(0, 0), out var inverseTiny));
        Assert.Null(inverseTiny);
        Assert.False(CoordinateTransform.TryWorldToScreen(new(1, double.MaxValue), new(new(0, 0), 1), new(0, double.MaxValue), out var added));
        Assert.Null(added);
        Assert.False(CoordinateTransform.TryScreenToWorld(new(1, double.MaxValue), new(new(0, double.MaxValue), 1), new(0, 0), out var inverseAdded));
        Assert.Null(inverseAdded);
    }

    [Fact]
    public void RequiredTransformArgumentsThrowWhenNull()
    {
        var camera = new CameraState(new(0, 0), 1);
        var origin = new ScreenPoint(0, 0);
        var rect = new VirtualRect(new(0, 0), new(1, 1));
        var screenRect = new ScreenRect(origin, new(1, 1));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryWorldToScreen(null!, camera, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryWorldToScreen(new(0, 0), null!, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryWorldToScreen(new(0, 0), camera, null!, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryScreenToWorld(null!, camera, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryScreenToWorld(origin, null!, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryScreenToWorld(origin, camera, null!, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryWorldRectToScreen(null!, camera, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryWorldRectToScreen(rect, null!, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryWorldRectToScreen(rect, camera, null!, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryScreenRectToWorld(null!, camera, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryScreenRectToWorld(screenRect, null!, origin, out _));
        Assert.Throws<ArgumentNullException>(() => CoordinateTransform.TryScreenRectToWorld(screenRect, camera, null!, out _));
    }
}

