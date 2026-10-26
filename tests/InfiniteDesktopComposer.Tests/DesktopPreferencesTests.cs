using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Persistence;

namespace InfiniteDesktopComposer.Tests;

public sealed class DesktopPreferencesTests
{
    [Fact]
    public void DefaultsPreservePhysicsAndRequireExplicitStartupOptIn()
    {
        var desktop = WorkspaceUserSettings.Default.Desktop;
        Assert.True(desktop.Hud.Enabled);
        Assert.Null(desktop.Hud.MonitorId);
        Assert.Equal(TimeSpan.FromSeconds(2), desktop.Hud.VisibleFor);
        Assert.Equal(TimeSpan.FromMilliseconds(900), desktop.Hud.FadeDuration);
        Assert.True(desktop.Inertia.Enabled);
        Assert.Equal(.92, desktop.Inertia.RetentionPerFrame);
        Assert.Equal(.02, desktop.Inertia.StopSpeed);
        Assert.False(desktop.StartWithWindows);
        Assert.False(desktop.StartInputOnLaunch);
    }

    [Fact]
    public void ExclusionsAreTrimmedDeduplicatedAndDefensivelyCopied()
    {
        string[] processes = [" app ", "APP", "other"];
        string[] classes = [" Fixture "];
        var desktop = new DesktopPreferences(excludedProcessNames: processes, excludedClassNames: classes);
        processes[0] = "mutated"; classes[0] = "mutated";
        Assert.Equal(["app", "other"], desktop.ExcludedProcessNames);
        Assert.Equal(["Fixture"], desktop.ExcludedClassNames);
        Assert.Throws<NotSupportedException>(() => { ((IList<string>)desktop.ExcludedProcessNames).Add("x"); });
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(.49)]
    [InlineData(1)]
    public void InvalidRetentionIsRejected(double value) => Assert.Throws<ArgumentOutOfRangeException>(() => new InertiaSettings(retentionPerFrame: value));

    [Theory]
    [InlineData(0)]
    [InlineData(double.NaN)]
    [InlineData(1.01)]
    public void InvalidStopSpeedIsRejected(double value) => Assert.Throws<ArgumentOutOfRangeException>(() => new InertiaSettings(stopSpeed: value));

    [Fact]
    public void HudAndExclusionLimitsRejectInvalidSavedInput()
    {
        Assert.Throws<ArgumentException>(() => new HudPreferences(monitorId: " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HudPreferences(visibleFor: TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HudPreferences(fadeDuration: TimeSpan.FromSeconds(11)));
        Assert.Throws<ArgumentException>(() => new DesktopPreferences(excludedProcessNames: [" "]));
        Assert.Throws<ArgumentException>(() => new DesktopPreferences(excludedClassNames: [new string('x', 513)]));
    }
}
