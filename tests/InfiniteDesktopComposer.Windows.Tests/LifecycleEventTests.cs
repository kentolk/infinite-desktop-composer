using System.Diagnostics;
using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class LifecycleEventTests(ITestOutputHelper output)
{
    [Fact]
    public async Task SourceObservesOwnedCreateMoveMinimizeRestoreDestroyAndStopsAfterDisposal()
    {
        var source = new WindowsWindowEventSource();
        var count = 0;
        EventHandler handler = (_, _) => Interlocked.Increment(ref count);
        source.Invalidated += handler;
        try
        {
            await source.StartAsync(TestContext.Current.CancellationToken);
            // WinEvent notifications must arrive before the one-second topology backstop.
            var watch = Stopwatch.StartNew();
            var beforeDestroy = 0;
            using (var fixture = new NativeWindowFixture())
            {
                await ChangedAfter(0, () => Volatile.Read(ref count));
                var previous = Volatile.Read(ref count);
                Assert.True(SetWindowPos(fixture.Normal, 0, 180, 190, 480, 340, 0x0014));
                await ChangedAfter(previous, () => Volatile.Read(ref count));
                previous = Volatile.Read(ref count);
                ShowWindow(fixture.Normal, 6);
                await ChangedAfter(previous, () => Volatile.Read(ref count));
                previous = Volatile.Read(ref count);
                ShowWindow(fixture.Normal, 4);
                await ChangedAfter(previous, () => Volatile.Read(ref count));
                previous = Volatile.Read(ref count);
                ShowWindow(fixture.Normal, 3);
                await ChangedAfter(previous, () => Volatile.Read(ref count));
                previous = Volatile.Read(ref count);
                ShowWindow(fixture.Normal, 4);
                await ChangedAfter(previous, () => Volatile.Read(ref count));
                beforeDestroy = Volatile.Read(ref count);
            }
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), "Lifecycle events should not wait for periodic rescans.");
            await ChangedAfter(beforeDestroy, () => Volatile.Read(ref count));
            await source.DisposeAsync();
            var afterDispose = Volatile.Read(ref count);
            using (var fixture = new NativeWindowFixture())
            {
                SetWindowPos(fixture.Normal, 0, 220, 230, 480, 340, 0x0014);
                await Task.Delay(1100, TestContext.Current.CancellationToken);
            }
            Assert.Equal(afterDispose, Volatile.Read(ref count));
        }
        finally { await source.DisposeAsync(); }
    }

    [Fact]
    public async Task SourceCoalescesBurstAndStillProvidesPeriodicBackstop()
    {
        var source = new WindowsWindowEventSource();
        var count = 0;
        EventHandler handler = (_, _) => Interlocked.Increment(ref count);
        source.Invalidated += handler;
        try
        {
            await source.StartAsync(TestContext.Current.CancellationToken);
            using var fixture = new NativeWindowFixture();
            await Task.Delay(100, TestContext.Current.CancellationToken);
            var burstStarted = Environment.TickCount64;
            var before = Volatile.Read(ref count);
            for (var index = 0; index < 300; index++)
                Assert.True(SetWindowPos(fixture.Normal, 0, 180 + index % 2, 190, 480, 340, 0x0014));
            await Task.Delay(200, TestContext.Current.CancellationToken);
            var observed = Volatile.Read(ref count) - before;
            var elapsedMilliseconds = Environment.TickCount64 - burstStarted;
            // The synchronous cross-thread moves themselves can exceed 500 ms on a busy desktop.
            // Preserve the source's 50 ms rate limit, allowing one publication at the interval boundary.
            var maximumPublications = checked((int)(elapsedMilliseconds / 50) + 1);
            output.WriteLine($"Burst invalidations={observed}; elapsedMs={elapsedMilliseconds}; maximumAt50ms={maximumPublications}.");
            Assert.InRange(observed, 1, maximumPublications);
            before = Volatile.Read(ref count);
            await Task.Delay(1200, TestContext.Current.CancellationToken);
            Assert.True(Volatile.Read(ref count) > before, "Periodic backstop must detect display changes without a WinEvent.");
        }
        finally { await source.DisposeAsync(); }
    }

    private static async Task ChangedAfter(int before, Func<int> current)
    {
        var watch = Stopwatch.StartNew();
        while (current() <= before && watch.Elapsed < TimeSpan.FromMilliseconds(750))
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(current() > before, "WinEvent invalidation was not received before topology backstop.");
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
}
