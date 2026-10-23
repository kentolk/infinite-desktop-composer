using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class GeometryTests
{
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Nonfinite_coordinates_cannot_be_saved(double invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VirtualPoint(invalid, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VirtualPoint(0, invalid));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Size_and_zoom_must_be_positive_finite_values(double invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VirtualSize(invalid, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VirtualSize(1, invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CameraState(new VirtualPoint(0, 0), invalid));
    }

    [Fact]
    public void Distant_and_negative_coordinates_remain_valid_without_screen_clamping()
    {
        var bounds = new VirtualRect(new VirtualPoint(-1_000_000_000, 9_000_000_000), new VirtualSize(640, 480));
        var camera = new CameraState(bounds.Position, 0.25);

        Assert.Equal(-1_000_000_000, bounds.Position.X);
        Assert.Equal(9_000_000_000, camera.Position.Y);
        Assert.Equal(0.25, camera.Zoom);
    }

    [Fact]
    public void Geometry_rejects_missing_components()
    {
        Assert.Throws<ArgumentNullException>(() => new VirtualRect(null!, new VirtualSize(1, 1)));
        Assert.Throws<ArgumentNullException>(() => new VirtualRect(new VirtualPoint(0, 0), null!));
        Assert.Throws<ArgumentNullException>(() => new CameraState(null!, 1));
    }
}
