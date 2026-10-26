using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class DesktopSettingsCommitTests
{
    [Fact]
    public async Task SameExplicitSaveRetriesInertiaAfterPersistenceRacesWithOverview()
    {
        await using var fixture = new WorkspaceCoordinatorTests.Fixture();
        var token = TestContext.Current.CancellationToken;
        await fixture.Coordinator.InitializeAsync(token);
        var settings = new WorkspaceUserSettings(WorkspaceUserSettings.Default.Hotkey, WorkspaceUserSettings.Default.LaunchPolicy,
            false, new(inertia: new(false)));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Persistence.BeforeSettingsSave = async _ => { entered.SetResult(); await release.Task; };
        var saving = DesktopSettingsCommit.SaveAsync(fixture.Coordinator, fixture.Controller, settings, token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
        Assert.True(fixture.Controller.Dispatch(new EnterOverview()).Applied);
        release.SetResult();
        Assert.NotNull(await saving);
        Assert.False(fixture.Coordinator.Settings.Desktop.Inertia.Enabled);
        Assert.True(fixture.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)).Applied);
        fixture.Persistence.BeforeSettingsSave = null;
        Assert.Null(await DesktopSettingsCommit.SaveAsync(fixture.Coordinator, fixture.Controller, settings, token));
        InertiaControllerTests.Fling(fixture.Controller);
        Assert.Equal(ComposerMode.Normal, fixture.Controller.Snapshot.Mode);
        Assert.False(fixture.Controller.IsInertiaRunning);
    }

    [Fact]
    public void SameExplicitSaveRetriesFailedAutostartDisableWithoutTouchingMatchingState()
    {
        var service = new Autostart { Enabled = true, Fail = true };
        Assert.Throws<IOException>(() => DesktopSettingsCommit.ApplyAutostart(service, false));
        Assert.True(service.IsEnabled);
        service.Fail = false;
        DesktopSettingsCommit.ApplyAutostart(service, false);
        Assert.False(service.IsEnabled);
        Assert.Equal(2, service.Writes);
        DesktopSettingsCommit.ApplyAutostart(service, false);
        Assert.Equal(2, service.Writes);
    }

    private sealed class Autostart : IAutostartService
    {
        public bool Enabled, Fail;
        public int Writes;
        public bool IsEnabled => Enabled;
        public bool HasRegistration => Enabled;
        public void SetEnabled(bool enabled)
        { Writes++; if (Fail) throw new IOException("registry temporarily unavailable"); Enabled = enabled; }
    }
}
