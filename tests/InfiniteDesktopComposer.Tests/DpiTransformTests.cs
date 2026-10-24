using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Tests;

public sealed class DpiTransformTests
{
    [Theory]
    [InlineData(96, 96)] [InlineData(120, 120)] [InlineData(144, 144)] [InlineData(192, 192)] [InlineData(120, 192)]
    public void LocalConversionsRoundTripWithPerAxisDpi(double xDpi, double yDpi)
    {
        var origin = new ScreenPoint(-1920, -500);
        var dpi = new DpiScale(xDpi, yDpi);
        Assert.Equal(xDpi / 96, dpi.ScaleX);
        Assert.Equal(yDpi / 96, dpi.ScaleY);
        Assert.True(DpiTransform.TryToDip(new(-1680, -260), origin, dpi, out var dip));
        Assert.Equal(240 / dpi.ScaleX, dip!.X);
        Assert.Equal(240 / dpi.ScaleY, dip.Y);
        Assert.True(DpiTransform.TryToPixels(dip, origin, dpi, out var pixels));
        Assert.Equal(new ScreenPoint(-1680, -260), pixels);
    }

    [Fact]
    public void EachMonitorHasItsOwnLocalOriginAtSeam()
    {
        Assert.True(DpiTransform.TryToDip(new(1920, 0), new(1920, 0), new(144, 144), out var right));
        Assert.Equal(new DipPoint(0, 0), right);
        Assert.True(DpiTransform.TryToDip(new(1920, 0), new(0, 0), new(96, 96), out var left));
        Assert.Equal(new DipPoint(1920, 0), left);
    }

    [Fact]
    public void NonfiniteDerivedMathFailsAtomically()
    {
        Assert.False(DpiTransform.TryToDip(new(double.MaxValue, 0), new(-double.MaxValue, 0), new(96, 96), out var dip));
        Assert.Null(dip);
        Assert.False(DpiTransform.TryToPixels(new(double.MaxValue, 0), new(0, 0), new(192, 192), out var pixels));
        Assert.Null(pixels);
    }

    [Fact]
    public void DpiAndDipValidationRejectInvalidScales()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DipPoint(double.PositiveInfinity, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DpiScale(0, 96));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DpiScale(96, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DpiScale(double.Epsilon, 96));
    }

    [Fact]
    public void TinyLocalCoordinatesCannotSilentlyCollapseToZero()
    {
        Assert.False(DpiTransform.TryToDip(new(double.Epsilon, 1), new(0, 0), new(192, 96), out var dip));
        Assert.Null(dip);
        Assert.False(DpiTransform.TryToPixels(new(double.Epsilon, 1), new(0, 0), new(48, 96), out var pixels));
        Assert.Null(pixels);
    }

    [Fact]
    public void OriginCancellationPreservesLocalCoordinates()
    {
        Assert.True(DpiTransform.TryToDip(new(double.MaxValue, -double.MaxValue), new(double.MaxValue, -double.MaxValue), new(144, 192), out var dip));
        Assert.Equal(new DipPoint(0, 0), dip);
        Assert.True(DpiTransform.TryToPixels(dip!, new(double.MaxValue, -double.MaxValue), new(144, 192), out var pixels));
        Assert.Equal(new ScreenPoint(double.MaxValue, -double.MaxValue), pixels);
        Assert.False(DpiTransform.TryToPixels(new(0, double.MaxValue), new(0, double.MaxValue), new(96, 96), out var overflow));
        Assert.Null(overflow);
    }

    [Fact]
    public void RequiredConversionArgumentsThrowWhenNull()
    {
        var origin = new ScreenPoint(0, 0);
        var dpi = new DpiScale(96, 96);
        Assert.Throws<ArgumentNullException>(() => DpiTransform.TryToDip(null!, origin, dpi, out _));
        Assert.Throws<ArgumentNullException>(() => DpiTransform.TryToDip(origin, null!, dpi, out _));
        Assert.Throws<ArgumentNullException>(() => DpiTransform.TryToDip(origin, origin, null!, out _));
        Assert.Throws<ArgumentNullException>(() => DpiTransform.TryToPixels(null!, origin, dpi, out _));
        Assert.Throws<ArgumentNullException>(() => DpiTransform.TryToPixels(new(0, 0), null!, dpi, out _));
        Assert.Throws<ArgumentNullException>(() => DpiTransform.TryToPixels(new(0, 0), origin, null!, out _));
    }
}

