using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Restoration;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class RestoreDiscoveryTests
{
    [Theory]
    [InlineData("EnumWindows")]
    [InlineData("ReadWindow")]
    public async Task IncompleteInventoryNeverAuthorizesLaunch(string operation)
    {
        await using var server = await MovementTests.Server.Start();
        var failure = new ProbeFailure(operation == "EnumWindows" ? null : (nint)server.Selections[0].HandleValue, operation, 5, "injected incomplete scan");
        await using var source = new WindowsRuntimeWindowSource(new SnapshotCatalog(new([], [], [failure])));
        var starts = 0;
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return null; });
        var result = await launcher.LaunchAsync(Placement(new("WindowProbes")), Policy, TestContext.Current.CancellationToken);
        Assert.Equal(0, starts); Assert.Equal(LaunchStatus.Denied, result.Status);
        await Assert.ThrowsAsync<WindowMatchIndeterminateException>(() => source.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnreadableRequiredTitleIsUncertaintyRatherThanAnEmptyNonmatch()
    {
        await using var server = await MovementTests.Server.Start();
        var observed = new WindowsWindowCatalog().Scan(new(Environment.ProcessId), TestContext.Current.CancellationToken).Windows.Single(window => window.Facts.Handle == server.Selections[0].HandleValue);
        var unreadable = observed with { Facts = observed.Facts with { Title = "" } };
        await using var source = new WindowsRuntimeWindowSource(new SnapshotCatalog(new([unreadable], [], [new(observed.Facts.Handle, "GetWindowTextW", 5, "injected")] )));
        var starts = 0; var matcher = new WindowMatchingService();
        var rule = new WindowMatchRule(observed.Facts.ProcessName, observed.Facts.ExecutablePath, observed.Facts.ClassName, ".+");
        var launcher = new WindowsApplicationLaunchService(source, matcher, _ => { starts++; return null; });
        var result = await launcher.LaunchAsync(Placement(rule), Policy, TestContext.Current.CancellationToken);
        Assert.Equal(0, starts); Assert.Equal(LaunchStatus.Denied, result.Status);
        var inventory = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Throws<WindowMatchIndeterminateException>(() => matcher.Match(rule, inventory.ToArray()));
        Assert.Equal(WindowMatchStatus.Unique, matcher.Match(new(rule.ProcessName, rule.ExecutablePath, rule.WindowClass), inventory.ToArray()).Status);
    }

    [Fact]
    public async Task GeometryDiagnosticsDoNotEraseKnownMatchingIdentity()
    {
        await using var server = await MovementTests.Server.Start();
        var observed = new WindowsWindowCatalog().Scan(new(Environment.ProcessId), TestContext.Current.CancellationToken).Windows.Single(window => window.Facts.Handle == server.Selections[0].HandleValue);
        await using var source = new WindowsRuntimeWindowSource(new SnapshotCatalog(new([observed], [], [new(observed.Facts.Handle, "GetWindowRect", 5, "injected geometry failure")])));
        var inventory = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(WindowMatchStatus.Unique, new WindowMatchingService().Match(new(observed.Facts.ProcessName, observed.Facts.ExecutablePath, observed.Facts.ClassName), inventory.ToArray()).Status);
    }

    [Fact]
    public void ProductionPlacementTopologyIncludesMeasuredDpiWithoutChangingPhysicalBounds()
    {
        var platform = new WindowsWindowMotionPlatform(new(Environment.ProcessId));
        var normal = platform.ReadTopology(); var placement = platform.ReadPlacementTopology();
        Assert.NotEmpty(placement.Monitors);
        Assert.All(placement.Monitors, monitor => { Assert.NotNull(monitor.Dpi); Assert.True(monitor.Dpi.DpiX > 0 && monitor.Dpi.DpiY > 0); });
        Assert.Equal(normal.Monitors.Select(m => m.Bounds), placement.Monitors.Select(m => m.Bounds));
    }

    private static LaunchPolicy Policy => new(1, TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(2));
    private static WindowPlacement Placement(WindowMatchRule rule) => new(Guid.NewGuid(), Guid.NewGuid(), rule, new(new(0, 0), new(300, 200)), launchProfile: new(Guid.NewGuid(), MovementTests.Server.Executable, isEnabled: true));
    private sealed class SnapshotCatalog(WindowScanResult snapshot) : IWindowCatalog
    {
        public WindowScanResult Scan(DiagnosticOptions options, CancellationToken cancellationToken = default) => snapshot;
    }
}
