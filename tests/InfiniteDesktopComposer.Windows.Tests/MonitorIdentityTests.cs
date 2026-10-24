using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Coordinates;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class MonitorIdentityTests
{
    [Fact]
    public void CatalogAndMovementTopologyUseSameStableDevicePaths()
    {
        var catalog = new WindowsWindowCatalog().Scan(new DiagnosticOptions(Environment.ProcessId), TestContext.Current.CancellationToken);
        var topology = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId)).ReadTopology();
        Assert.NotEmpty(catalog.Monitors);
        Assert.NotEmpty(topology.Monitors);
        // This machine supplies active DisplayConfig paths. A synthetic ambiguity test below
        // separately requires unknown identity instead of making up runtime identifiers.
        Assert.Contains(catalog.Monitors, monitor => monitor.PersistentDeviceId is not null);
        foreach (var monitor in catalog.Monitors)
        {
            var projected = Assert.Single(topology.Monitors, candidate => candidate.RuntimeId == monitor.Handle.ToInt64().ToString());
            Assert.Equal(monitor.PersistentDeviceId, projected.PersistentId);
            if (monitor.PersistentDeviceId is { } id)
            {
                Assert.StartsWith("\\\\?\\", id);
                Assert.DoesNotContain("DISPLAY1", id, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void CloneSourcesDuplicatePathsAndBlankPathsNeverGetGuessedIdentity()
    {
        var mappings = new (string Source, string Path)[] {
            ("\\\\.\\DISPLAY1", "\\\\?\\DISPLAY#A"), ("\\\\.\\DISPLAY2", "\\\\?\\DISPLAY#B"),
            ("\\\\.\\DISPLAY2", "\\\\?\\DISPLAY#C"), ("\\\\.\\DISPLAY3", "\\\\?\\DISPLAY#A"),
            ("\\\\.\\DISPLAY4", ""), ("\\\\.\\DISPLAY5", "\\\\?\\DISPLAY#E"),
            ("\\\\.\\display5", "\\\\?\\display#e") };
        var result = WindowsMonitorIdentityReader.SelectUnambiguous(mappings);
        Assert.Equal("\\\\?\\DISPLAY#E", Assert.Single(result).Value);
        Assert.True(result.ContainsKey("\\\\.\\DISPLAY5"));
    }
}
