using System.Text.Json;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Application.Sessions;
using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;
using Microsoft.Data.Sqlite;

namespace InfiniteDesktopComposer.Windows.Tests;

public sealed class DesktopSettingsPersistenceTests
{
    private const string Legacy = "{\"Modifiers\":3,\"VirtualKey\":112,\"MaxAttempts\":2,\"RetryDelayTicks\":12500000,\"WindowWaitTicks\":97500000,\"AutoRestoreLastActive\":false}";

    [Fact]
    public void LegacyFlatPreferencesRetainValuesAndGainSafeDesktopDefaults()
    {
        var settings = WorkspaceDefinitionCodec.DecodeSettings(Legacy);
        Assert.Equal(InputModifiers.Alt | InputModifiers.Control, settings.Hotkey.Modifiers);
        Assert.Equal(112u, settings.Hotkey.VirtualKey);
        Assert.Equal(2, settings.LaunchPolicy.MaxAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(1250), settings.LaunchPolicy.RetryDelay);
        Assert.False(settings.AutoRestoreLastActive);
        Assert.Equal(JsonSerializer.Serialize(DesktopPreferences.Default), JsonSerializer.Serialize(settings.Desktop));
        using var parsed = JsonDocument.Parse(WorkspaceDefinitionCodec.EncodeSettings(settings));
        Assert.Equal(2, parsed.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact]
    public void VersionTwoRoundtripsEveryPreferenceIncludingDisconnectedMonitor()
    {
        var original = new WorkspaceUserSettings(EmergencyHotkey.Default, WorkspaceUserSettings.Default.LaunchPolicy, false,
            new(new(false, "disconnected-monitor", TimeSpan.Zero, TimeSpan.FromSeconds(3)), new(false, .8, .05), ["app"], ["Fixture"], true, true));
        var decoded = WorkspaceDefinitionCodec.DecodeSettings(WorkspaceDefinitionCodec.EncodeSettings(original));
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(decoded));
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{\"Version\":99}")]
    [InlineData("{\"Version\":0}")]
    [InlineData("{\"Version\":2}")]
    public void InvalidOrFutureSettingsAreRejected(string payload) => Assert.Throws<InvalidDataException>(() => WorkspaceDefinitionCodec.DecodeSettings(payload));

    [Theory]
    [InlineData("{\"Version\":99}")]
    [InlineData("not-json")]
    public async Task RejectedSettingsCannotBeOverwrittenThroughDesktopSave(string payload)
    {
        var directory = Path.Combine(Path.GetTempPath(), "IDC-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); var path = Path.Combine(directory, "workspaces.db");
        try
        {
            await using (var initial = new SqliteWorkspaceStore(path)) { }
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open(); using var write = connection.CreateCommand();
                write.CommandText = "INSERT INTO UserSettings(Key,Value) VALUES('preferences',$payload)";
                write.Parameters.AddWithValue("$payload", payload); write.ExecuteNonQuery();
            }
            await using (var reopened = new SqliteWorkspaceStore(path))
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetSettingsAsync(TestContext.Current.CancellationToken));
                var state = new ComposerStateStore(new(new(Guid.NewGuid(), "Rejected preferences"), new CameraState(new(0, 0), 1), []));
                using var controller = new ComposerController(state);
                var platform = new WindowsWindowMotionPlatform(new(Environment.ProcessId));
                await using var engine = new WindowManagementEngine(controller, state, platform, reopened.RecoveryJournal);
                var forbidden = new NoDiscoveryOrLaunch();
                await using var coordinator = new WorkspaceCoordinator(reopened, state, controller, engine,
                    forbidden, new WindowMatchingService(), forbidden, () => throw new InvalidOperationException("topology must not be read"));
                await Assert.ThrowsAsync<InvalidDataException>(() => coordinator.InitializeAsync(TestContext.Current.CancellationToken));
                Assert.False(coordinator.IsSettingsReady);
                await Assert.ThrowsAsync<InvalidOperationException>(() => DesktopSettingsCommit.SaveAsync(coordinator, controller,
                    WorkspaceUserSettings.Default, TestContext.Current.CancellationToken));
                Assert.True(controller.Dispatch(new RequestRecovery()).Applied);
            }
            using var verify = new SqliteConnection($"Data Source={path};Pooling=False"); verify.Open();
            using var read = verify.CreateCommand(); read.CommandText = "SELECT Value FROM UserSettings WHERE Key='preferences'";
            Assert.Equal(payload, read.ExecuteScalar());
            read.CommandText = "PRAGMA user_version"; Assert.Equal(3L, read.ExecuteScalar());
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class NoDiscoveryOrLaunch : IRuntimeWindowSource, IApplicationLaunchService
    {
        public Task<IReadOnlyList<RuntimeWindow>> ReadAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("discovery is forbidden");
        public Task<LaunchResult> LaunchAsync(WindowPlacement placement, LaunchPolicy policy, CancellationToken cancellationToken) => throw new InvalidOperationException("launch is forbidden");
    }
}
