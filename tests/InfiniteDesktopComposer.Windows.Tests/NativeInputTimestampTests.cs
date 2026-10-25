using InfiniteDesktopComposer.Infrastructure.Windows.Input;

namespace InfiniteDesktopComposer.Windows.Tests;

public sealed class NativeInputTimestampTests
{
    [Theory]
    [InlineData(1000u, 1250L, 1000.0)]
    [InlineData(4294967290u, 4294967300L, 4294967290.0)]
    [InlineData(7u, 4294967316L, 4294967303.0)]
    [InlineData(4294967290u, 8589934596L, 8589934586.0)]
    [InlineData(15u, 12884901919L, 12884901903.0)]
    [InlineData(1003u, 1000L, 1003.0)]
    public void Native_event_time_is_expanded_into_the_nearest_uptime_epoch(
        uint captured, long currentUptime, double expected)
    {
        Assert.Equal(expected, NativeInputTimestamp.Expand(captured, currentUptime));
    }

    [Fact]
    public void Delayed_delivery_does_not_replace_event_time_with_processing_time()
    {
        var firstDelivery = NativeInputTimestamp.Expand(4294967290u, 4294967300L);
        var delayedDelivery = NativeInputTimestamp.Expand(4294967290u, 4294967500L);

        Assert.Equal(4294967290.0, firstDelivery);
        Assert.Equal(firstDelivery, delayedDelivery);
    }
}
