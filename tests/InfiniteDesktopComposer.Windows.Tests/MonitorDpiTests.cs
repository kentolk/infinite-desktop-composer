using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Infrastructure.Windows;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class MonitorDpiTests
{
    [Fact]
    public void ScanMeasuresEveryLiveMonitorWithoutChangingCallerContextOrLeakingProbeWindows()
    {
        var before = GetThreadDpiAwarenessContext();
        var windowCount = OwnWindows();
        var scan = new WindowsWindowCatalog().Scan(new DiagnosticOptions(Environment.ProcessId), TestContext.Current.CancellationToken);
        Assert.NotEmpty(scan.Monitors);
        Assert.All(scan.Monitors, monitor =>
        {
            Assert.True(monitor.EffectiveDpiX > 0);
            Assert.Equal(monitor.EffectiveDpiX, monitor.EffectiveDpiY);
        });
        Assert.True(AreDpiAwarenessContextsEqual(before, GetThreadDpiAwarenessContext()));
        Assert.Equal(windowCount, OwnWindows());
    }

    [Fact]
    public void ProbeFailureRestoresUnawareCallerAndDestroysItsOwnWindow()
    {
        var original = NativeMethods.SetThreadDpiAwarenessContext(-1);
        Assert.NotEqual(0, original);
        try
        {
            var before = GetThreadDpiAwarenessContext();
            var count = OwnWindows();
            var failures = new List<ProbeFailure>();
            // A real probe is created, but deliberately supplied HMONITOR is invalid.
            var result = InfiniteDesktopComposer.Infrastructure.Windows.Coordinates.MonitorDpiProbe.Measure(
                0, new NativeMethods.Rect { Left = 0, Top = 0, Right = 100, Bottom = 100 }, failures);
            Assert.Null(result);
            Assert.Contains(failures, failure => failure.Operation == "MonitorDpi.MonitorFromWindow");
            Assert.True(AreDpiAwarenessContextsEqual(before, GetThreadDpiAwarenessContext()));
            Assert.Equal(count, OwnWindows());
            failures.Clear();
            Assert.Null(InfiniteDesktopComposer.Infrastructure.Windows.Coordinates.MonitorDpiProbe.Measure(0, default, failures));
            Assert.Single(failures);
            Assert.True(AreDpiAwarenessContextsEqual(before, GetThreadDpiAwarenessContext()));
        }
        finally { NativeMethods.SetThreadDpiAwarenessContext(original); }
    }

    private static int OwnWindows()
    {
        var count = 0;
        Callback callback = (window, _) => { GetWindowThreadProcessId(window, out var id); if (id == Environment.ProcessId) count++; return true; };
        EnumWindows(callback, 0);
        GC.KeepAlive(callback);
        return count;
    }
    private delegate bool Callback(nint window, nint parameter);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint a, nint b);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, nint parameter);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint id);
}
