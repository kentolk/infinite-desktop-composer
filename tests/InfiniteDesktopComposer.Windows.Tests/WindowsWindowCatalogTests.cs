using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Infrastructure.Windows;

namespace InfiniteDesktopComposer.Windows.Tests;

public sealed class WindowsWindowCatalogTests
{
    private static WindowDiagnostic FixtureWindow(WindowScanResult scan, nint handle)
    {
        // Keep assertion failure output limited to fixture HWNDs, never arbitrary user-window titles.
        var fixtureWindows = scan.Windows.Where(item => item.Facts.Handle == handle).ToArray();
        return Assert.Single(fixtureWindows);
    }

    [Fact]
    public void ScanObservesNativeFixtureIdentityPhysicalGeometryAndProcessMetadata()
    {
        using var fixture = new NativeWindowFixture();
        var scan = new WindowsWindowCatalog().Scan(new DiagnosticOptions(int.MaxValue), TestContext.Current.CancellationToken);
        var window = FixtureWindow(scan, fixture.Normal);

        Assert.Equal(Environment.ProcessId, window.Facts.ProcessId);
        Assert.Equal(NativeWindowFixture.Title, window.Facts.Title);
        Assert.Equal(fixture.ClassName, window.Facts.ClassName);
        Assert.Equal(new PixelRect(80, 90, 440, 310), window.Facts.Bounds);
        Assert.True(window.Facts.FrameBounds?.IsUsable);
        Assert.True(window.Facts.Dpi > 0);
        Assert.True(window.Facts.IsVisible);
        Assert.False(window.Facts.IsCloaked);
        Assert.True(window.Facts.IsEnabled);
        Assert.False(window.Facts.IsMinimized);
        Assert.False(window.Facts.IsMaximized);
        Assert.Equal(WindowAccess.Accessible, window.Facts.Access);
        Assert.Equal(ProtectionState.None, window.Facts.ProcessProtection);
        Assert.False(window.Facts.HasHigherIntegrity);
        Assert.False(string.IsNullOrEmpty(window.Facts.ExecutablePath));
        Assert.False(string.IsNullOrEmpty(window.Facts.ProcessName));
        Assert.True(window.Decision.IsCandidate, string.Join(", ", window.Decision.Reasons));
        Assert.Contains(scan.Monitors, monitor => monitor.IsPrimary && monitor.Bounds.IsUsable && monitor.WorkArea.IsUsable);
        // Device identity is optional, but phase 6 supplies actual DisplayConfig paths when available.
        Assert.All(scan.Monitors.Where(monitor => monitor.PersistentDeviceId is not null),
            monitor => Assert.StartsWith("\\\\?\\", monitor.PersistentDeviceId!));
        var stableIds = scan.Monitors.Select(monitor => monitor.PersistentDeviceId).OfType<string>().ToArray();
        Assert.Equal(stableIds.Length, stableIds.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ScanExcludesOwnedToolHiddenDisabledAndNoActivateFixtures()
    {
        using var fixture = new NativeWindowFixture();
        var scan = new WindowsWindowCatalog().Scan(new DiagnosticOptions(int.MaxValue), TestContext.Current.CancellationToken);

        AssertExcluded(fixture.Owned, WindowExclusionReason.OwnedOrDialog);
        AssertExcluded(fixture.Tool, WindowExclusionReason.ToolWindow);
        AssertExcluded(fixture.Hidden, WindowExclusionReason.Hidden);
        AssertExcluded(fixture.Disabled, WindowExclusionReason.Disabled);
        AssertExcluded(fixture.NoActivate, WindowExclusionReason.NoActivate);
        Assert.Equal(fixture.Normal, FixtureWindow(scan, fixture.Owned).Facts.OwnerHandle);

        void AssertExcluded(nint handle, WindowExclusionReason reason)
        {
            var window = FixtureWindow(scan, handle);
            Assert.False(window.Decision.IsCandidate);
            Assert.Contains(reason, window.Decision.Reasons);
        }
    }

    [Fact]
    public void ScanAfterFixtureDestructionDoesNotRetainOldHandles()
    {
        var catalog = new WindowsWindowCatalog();
        var fixture = new NativeWindowFixture();
        var handles = fixture.Handles.ToArray();
        Assert.Contains(catalog.Scan(new DiagnosticOptions(Environment.ProcessId), TestContext.Current.CancellationToken).Windows,
            window => window.Facts.Handle == fixture.Normal);

        fixture.Dispose();
        var scan = catalog.Scan(new DiagnosticOptions(Environment.ProcessId), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(scan.Windows,
            window => handles.Contains(window.Facts.Handle) && window.Facts.ClassName == fixture.ClassName);
    }

    [Fact]
    public void ScanHonorsAlreadyCancelledToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => new WindowsWindowCatalog()
            .Scan(new DiagnosticOptions(Environment.ProcessId), cancellation.Token));
    }

    [Fact]
    public void ScanSeparatesCaptureProtectionFromUnprotectedProcess()
    {
        using var fixture = new NativeWindowFixture();
        var scan = new WindowsWindowCatalog().Scan(new DiagnosticOptions(int.MaxValue), TestContext.Current.CancellationToken);
        var window = FixtureWindow(scan, fixture.CaptureProtected);

        Assert.Equal(ProtectionState.Protected, window.Facts.CaptureProtection);
        Assert.Equal(ProtectionState.None, window.Facts.ProcessProtection);
        Assert.False(window.Decision.IsCandidate);
        Assert.Contains(WindowExclusionReason.Protected, window.Decision.Reasons);
    }
}
