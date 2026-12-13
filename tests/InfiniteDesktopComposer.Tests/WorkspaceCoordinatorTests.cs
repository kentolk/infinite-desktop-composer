using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Application.Sessions;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class WorkspaceCoordinatorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static WorkspaceDefinition Definition(string name = "Saved", int count = 1, bool enabled = false)
    {
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), name);
        return new(new(workspace, new CameraState(new(0, 0), .75), Enumerable.Range(0, count).Select(index =>
            new WindowPlacement(Guid.NewGuid(), workspace.Id, new("fixture", "fixture.exe", "fixture", priority: index), new(new(600 + index * 50, 350), new(400, 250)),
                launchProfile: enabled ? new(Guid.NewGuid(), "fixture.exe", isEnabled: true) : null))));
    }
    private static RuntimeWindow Runtime(long handle = 1, string process = "fixture") => new(Guid.NewGuid(), (nint)handle, 10, process, "fixture.exe", "fixture", "Editor");

    [Fact]
    public async Task FailedSettingsInitializationNeverAuthorizesSavingDefaults()
    {
        await using var f = new Fixture();
        f.Persistence.ReadSettings = _ => throw new InvalidDataException("future or corrupt settings");
        await Assert.ThrowsAsync<InvalidDataException>(() => f.Coordinator.InitializeAsync(Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Coordinator.SaveSettingsAsync(WorkspaceUserSettings.Default, Token));
        Assert.Equal(0, f.Persistence.SettingsWrites);
        Assert.True(f.Controller.Dispatch(new RequestRecovery()).Applied);
    }

    [Fact]
    public async Task SaveRequestedDuringInitializationCannotQueueStaleDefaultsForLater()
    {
        await using var f = new Fixture();
        var loaded = new TaskCompletionSource<WorkspaceUserSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selected = new WorkspaceUserSettings(WorkspaceUserSettings.Default.Hotkey, WorkspaceUserSettings.Default.LaunchPolicy,
            false, new(hud: new(monitorId: "saved-monitor"), inertia: new(false)));
        f.Persistence.ReadSettings = _ => loaded.Task;
        var initializing = f.Coordinator.InitializeAsync(Token);
        async Task SaveStaleAsync() => await f.Coordinator.SaveSettingsAsync(WorkspaceUserSettings.Default, Token);
        var staleSave = SaveStaleAsync();
        loaded.SetResult(selected);
        await initializing;
        await Assert.ThrowsAsync<InvalidOperationException>(() => staleSave);
        Assert.Equal(0, f.Persistence.SettingsWrites);
        Assert.Same(selected, f.Coordinator.Settings);
    }

    [Fact]
    public async Task StartupRestoresOnlyLastActiveAndExistingUniqueBeforeLaunch()
    {
        var first = Definition("First"); var second = Definition("Second", enabled: true);
        await using var f = await Fixture.Create(second); f.Persistence.Definitions[first.Session.Workspace.Id] = first;
        f.Runtime.Windows = [Runtime()];
        var result = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.NotNull(result); Assert.Equal(second.Session.Workspace.Id, result.Workspace.Id);
        Assert.Equal(RestoreWindowStatus.Restored, Assert.Single(result.Windows).Status);
        Assert.Equal(second.Session.Workspace.Id, f.Controller.Snapshot.Session.Workspace.Id);
        Assert.Equal(0, f.Launcher.Calls); Assert.Single(f.Engine.Snapshot.ManagedWindowIds);
        Assert.Equal(first, f.Persistence.Definitions[first.Session.Workspace.Id]);
    }

    [Fact]
    public async Task StartupRecoveryAndDisabledAutomaticRestoreDoNotEnumerateOrLaunch()
    {
        await using var f = await Fixture.Create(Definition(enabled: true));
        f.Engine.RequestRecovery(); f.Controller.Dispatch(new RequestRecovery());
        Assert.Null(await f.Coordinator.RestoreLastActiveAsync(Token));
        Assert.Equal(0, f.Runtime.Reads); Assert.Equal(0, f.Launcher.Calls);
        await f.Coordinator.SaveSettingsAsync(new(f.Coordinator.Settings.Hotkey, f.Coordinator.Settings.LaunchPolicy, false), Token);
        Assert.Null(await f.Coordinator.RestoreLastActiveAsync(Token));
        Assert.False(f.Persistence.Settings.AutoRestoreLastActive);
    }

    [Fact]
    public async Task EquivalentMissingProfilesCannotRepeatAnUnresolvedLaunchInOneRestore()
    {
        await using var f = await Fixture.Create(Definition(count: 2, enabled: true));
        f.Launcher.Action = (_, _, _) => Task.FromResult(new LaunchResult(LaunchStatus.TimedOut, 1));
        var result = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(1, f.Launcher.Calls);
        Assert.Equal(2, result!.Windows.Count);
        Assert.All(result.Windows, window => Assert.NotEqual(RestoreWindowStatus.Restored, window.Status));
    }

    [Fact]
    public async Task DistinctArgumentProfilesRetainTheirSeparateLaunchPermission()
    {
        var original = Definition(count: 2, enabled: true);
        var definition = new WorkspaceDefinition(new(original.Session.Workspace, original.Session.Camera,
            original.Session.Windows.Select((window, index) => window.WithLaunchProfile(new(Guid.NewGuid(), "fixture.exe", ["document-" + index], isEnabled: true)))));
        await using var f = await Fixture.Create(definition);
        f.Launcher.Action = (_, _, _) => Task.FromResult(new LaunchResult(LaunchStatus.TimedOut, 1));
        await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(2, f.Launcher.Calls);
    }

    [Fact]
    public async Task LatchedRecoveryBlocksRestorationBeforeTheQueuedModeCommand()
    {
        await using var f = await Fixture.Create(Definition(enabled: true)); f.Runtime.Windows = [Runtime()];
        f.Engine.RequestRecovery();
        Assert.Equal(ComposerMode.Normal, f.Controller.Snapshot.Mode);
        Assert.Null(await f.Coordinator.RestoreLastActiveAsync(Token));
        Assert.Equal(0, f.Runtime.Reads); Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task NativeReleaseForWorkspaceTransitionsIsOwnedByTheCoordinator(int operation)
    {
        await using var f = await Fixture.Create(Definition()); f.Runtime.Windows = [Runtime()];
        var recoveryOwnership = new List<bool>();
        f.Store.Changed += (_, snapshot) => { if (snapshot.Mode == ComposerMode.Recovery) recoveryOwnership.Add(f.Coordinator.HandlesRecoveryInternally); };
        if (operation == 0) await f.Coordinator.RestoreLastActiveAsync(Token);
        else if (operation == 1) await f.Coordinator.CreateWorkspaceAsync("New", Token);
        else await f.Coordinator.ManageNewAsync([new(1, 10, "fixture.exe", "fixture")], cancellationToken: Token);
        Assert.NotEmpty(recoveryOwnership);
        Assert.All(recoveryOwnership, Assert.True);
        Assert.False(f.Coordinator.HandlesRecoveryInternally);
    }

    [Fact]
    public async Task MissingDisabledProfileDoesNotLaunchAndRetainsSavedDefinition()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition);
        var result = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(RestoreWindowStatus.LaunchDenied, Assert.Single(result!.Windows).Status);
        Assert.Equal(0, f.Launcher.Calls);
        await f.Coordinator.FlushAsync(Token);
        Assert.Equal(definition.Session.Windows[0], Assert.Single(f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows));
    }

    [Fact]
    public async Task MissingEnabledProfileLaunchesThenFreshDiscoveryDeterminesBinding()
    {
        var definition = Definition(enabled: true); await using var f = await Fixture.Create(definition);
        var actual = Runtime();
        f.Launcher.Action = (_, _, _) => { f.Runtime.Windows = [actual]; return Task.FromResult(new LaunchResult(LaunchStatus.WindowReady, 1, actual.RuntimeId)); };
        var result = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(RestoreWindowStatus.Restored, Assert.Single(result!.Windows).Status);
        Assert.Equal(1, f.Launcher.Calls); Assert.True(f.Runtime.Reads >= 2);
        Assert.Equal(definition.Session.Windows[0].Id, Assert.Single(f.Engine.Snapshot.ManagedWindowIds));
    }

    [Fact]
    public async Task AmbiguousAndDuplicateSavedClaimsNeverBindOrLaunch()
    {
        await using var f = await Fixture.Create(Definition(count: 2, enabled: true)); f.Runtime.Windows = [Runtime()];
        var duplicate = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(2, duplicate!.Windows.Count); Assert.All(duplicate.Windows, result => Assert.Equal(RestoreWindowStatus.Ambiguous, result.Status));
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds); Assert.Equal(0, f.Launcher.Calls);
        f.Runtime.Windows = [Runtime(), Runtime(2)];
        var ambiguous = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.All(ambiguous!.Windows, result => Assert.Equal(RestoreWindowStatus.Ambiguous, result.Status));
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds); Assert.Equal(0, f.Launcher.Calls);
    }

    [Fact]
    public async Task UnknownMetadataCannotBecomeFalseNotFoundOrLaunchPermission()
    {
        await using var f = await Fixture.Create(Definition(enabled: true));
        f.Runtime.Windows = [new(Guid.NewGuid(), 1, 10, WindowMatchingService.UnknownProcessName, null, "fixture")];
        var result = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(RestoreWindowStatus.Failed, Assert.Single(result!.Windows).Status);
        Assert.Equal(0, f.Launcher.Calls); Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
    }

    [Fact]
    public async Task FreshAmbiguityAfterLaunchDoesNotTrustReturnedRuntimeToken()
    {
        await using var f = await Fixture.Create(Definition(enabled: true)); var first = Runtime();
        f.Launcher.Action = (_, _, _) => { f.Runtime.Windows = [first, Runtime(2)]; return Task.FromResult(new LaunchResult(LaunchStatus.WindowReady, 1, first.RuntimeId)); };
        var result = await f.Coordinator.RestoreLastActiveAsync(Token);
        Assert.Equal(RestoreWindowStatus.Ambiguous, Assert.Single(result!.Windows).Status);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
    }

    [Fact]
    public async Task TimeoutIsAnIsolatedResultAndCancellationStopsFurtherAdmission()
    {
        await using var f = await Fixture.Create(Definition(enabled: true));
        f.Launcher.Action = (_, _, _) => Task.FromResult(new LaunchResult(LaunchStatus.TimedOut, 1));
        Assert.Equal(RestoreWindowStatus.TimedOut, Assert.Single((await f.Coordinator.RestoreLastActiveAsync(Token))!.Windows).Status);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Launcher.Action = async (_, _, token) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return new(LaunchStatus.TimedOut, 1); };
        var restoring = f.Coordinator.RestoreLastActiveAsync(Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), Token); f.Coordinator.CancelRestore();
        var cancelled = await restoring;
        Assert.Equal(RestoreWindowStatus.Failed, Assert.Single(cancelled!.Windows).Status);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds); Assert.False(f.Coordinator.IsRestoring);
    }

    [Fact]
    public async Task AutosaveRetainsClosedOrUnresolvedWindowsAndProfiles()
    {
        var definition = Definition(enabled: true); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        f.Platform.Nodes.Remove(1); f.Engine.NotifyLifecycleChanged(); await f.Engine.DrainAsync(Token);
        Assert.Empty(f.Controller.Snapshot.Session.Windows);
        await f.Coordinator.FlushAsync(Token);
        Assert.Equal(definition.Session.Windows[0], Assert.Single(f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows));
    }

    [Fact]
    public async Task OverviewDraftAndRecoveryCleanupCannotOverwriteSavedIntent()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        f.Controller.Dispatch(new EnterOverview()); var draft = f.Controller.Snapshot.Draft!;
        f.Controller.Dispatch(new EditOverviewBounds(draft.Id, definition.Session.Windows[0].Id, new(new(900, 800), new(700, 500))));
        await f.Coordinator.FlushAsync(Token);
        Assert.Equal(definition.Session.Windows[0].Bounds, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0].Bounds);
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        await f.Engine.RestoreAsync(false, Token); await f.Engine.DrainAsync(Token); await f.Coordinator.FlushAsync(Token);
        Assert.Equal(definition.Session.Windows[0].Bounds, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0].Bounds);
        Assert.Empty(f.Controller.Snapshot.Session.Windows);
    }

    [Fact]
    public async Task CoalescedFlushPersistsLatestCameraAndRetriesVisibleFailure()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token); var writes = f.Persistence.Writes;
        for (var index = 0; index < 100; index++) ManagementTests.Pan(f.Controller, 1);
        await f.Coordinator.FlushAsync(Token);
        Assert.Equal(100, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Camera.Fallback.Position.X);
        Assert.Equal(writes + 1, f.Persistence.Writes);
        f.Persistence.Fail = true; ManagementTests.Pan(f.Controller, 20);
        await Assert.ThrowsAsync<IOException>(() => f.Coordinator.FlushAsync(Token)); Assert.NotNull(f.Coordinator.LastError);
        f.Persistence.Fail = false; await f.Coordinator.FlushAsync(Token);
        Assert.Equal(120, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Camera.Fallback.Position.X);
        Assert.Null(f.Coordinator.LastError);
    }

    [Fact]
    public async Task ProfileConfigurationUpdatesLiveModelAndNamedLayoutRemainsImmutable()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        var layout = await f.Coordinator.SaveLayoutAsync("Before", Token); var id = definition.Session.Windows[0].Id;
        var rule = new WindowMatchRule("fixture", "fixture.exe", "fixture", "^Editor$", 42, null);
        var profile = new LaunchProfile(Guid.NewGuid(), "fixture.exe", ["", "document with spaces"], isEnabled: true);
        await f.Coordinator.ConfigureWindowAsync(id, rule, false, profile, Token);
        ManagementTests.Pan(f.Controller, 10); await f.Coordinator.FlushAsync(Token);
        var actual = f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0];
        Assert.Equal(rule, actual.MatchRule); Assert.Same(profile, actual.LaunchProfile); Assert.False(actual.AutoLaunch);
        Assert.Equal(rule, f.Controller.Snapshot.Session.Windows[0].MatchRule);
        Assert.Equal(definition.Session.Windows[0].MatchRule, f.Persistence.Layouts[layout.Id].Definition.Session.Windows[0].MatchRule);
    }

    [Fact]
    public async Task ProfileConfigurationCannotModifyAnOpenOverviewSource()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        f.Controller.Dispatch(new EnterOverview());
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Coordinator.ConfigureWindowAsync(definition.Session.Windows[0].Id,
            definition.Session.Windows[0].MatchRule, true, new(Guid.NewGuid(), "fixture.exe", isEnabled: true), Token));
        Assert.Null(f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0].LaunchProfile);
    }

    [Fact]
    public async Task ProfileSaveFailurePreservesDatabaseAndKeepsExplicitEditRetryable()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        await f.Coordinator.FlushAsync(Token);
        var profile = new LaunchProfile(Guid.NewGuid(), "fixture.exe", isEnabled: true); f.Persistence.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => f.Coordinator.ConfigureWindowAsync(definition.Session.Windows[0].Id,
            definition.Session.Windows[0].MatchRule, true, profile, Token));
        Assert.Null(f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0].LaunchProfile);
        Assert.Same(profile, f.Controller.Snapshot.Session.Windows[0].LaunchProfile);
        Assert.NotNull(f.Coordinator.LastError);
        f.Persistence.Fail = false; await f.Coordinator.FlushAsync(Token);
        Assert.Same(profile, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0].LaunchProfile);
    }

    [Fact]
    public async Task OverviewEnteredDuringProfileSaveCapturesTheExplicitEdit()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        await f.Coordinator.FlushAsync(Token);
        var profile = new LaunchProfile(Guid.NewGuid(), "fixture.exe", isEnabled: true);
        f.Persistence.BeforeSave = () => { f.Persistence.BeforeSave = null; f.Controller.Dispatch(new EnterOverview()); };
        await f.Coordinator.ConfigureWindowAsync(definition.Session.Windows[0].Id, definition.Session.Windows[0].MatchRule, true, profile, Token);
        Assert.Same(profile, f.Controller.Snapshot.Draft!.Source.Windows[0].LaunchProfile);
        f.Controller.Dispatch(new CancelInput(InputCancelReason.Escape)); await f.Coordinator.FlushAsync(Token);
        Assert.Same(profile, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Windows[0].LaunchProfile);
    }

    [Fact]
    public async Task ReorderedStatePublicationCannotSaveAnOlderCamera()
    {
        var definition = Definition();
        await using var f = await Fixture.Create(definition, (store, controller) =>
        {
            store.Changed += (_, snapshot) =>
            {
                if (snapshot.Mode == ComposerMode.Normal && snapshot.Session.Camera.Fallback.Position.X == 10)
                    ManagementTests.Pan(controller, 20);
            };
        });
        f.Runtime.Windows = [Runtime()]; await f.Coordinator.RestoreLastActiveAsync(Token);
        ManagementTests.Pan(f.Controller, 10); await f.Coordinator.FlushAsync(Token);
        Assert.Equal(30, f.Controller.Snapshot.Session.Camera.Fallback.Position.X);
        Assert.Equal(30, f.Persistence.Definitions[definition.Session.Workspace.Id].Session.Camera.Fallback.Position.X);
    }

    [Fact]
    public async Task ExplicitResolveValidatesFreshCandidateAndDoesNotChooseArbitraryWindow()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); var first = Runtime(); f.Runtime.Windows = [first, Runtime(2)];
        await f.Coordinator.RestoreLastActiveAsync(Token);
        var id = definition.Session.Windows[0].Id;
        Assert.Equal(RestoreWindowStatus.Failed, (await f.Coordinator.ResolveWindowAsync(id, Guid.NewGuid(), Token)).Status);
        Assert.Equal(RestoreWindowStatus.Restored, (await f.Coordinator.ResolveWindowAsync(id, first.RuntimeId, Token)).Status);
        Assert.Single(f.Engine.Snapshot.ManagedWindowIds);
    }

    [Fact]
    public async Task NewEnrollmentUsesUniqueSavedPositionBeforeUserRule()
    {
        var definition = Definition(); await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime()];
        var result = await f.Coordinator.ManageNewAsync([new(1, 10, "fixture.exe", "fixture")], new(new(100, 100), new(800, 600)), Token);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(result).Outcome);
        Assert.Equal(definition.Session.Windows[0].Id, Assert.Single(f.Engine.Snapshot.ManagedWindowIds));
        Assert.Equal(600, f.Platform.Nodes[1].Bounds.Left);
    }

    [Fact]
    public async Task NewEnrollmentUsesUserRuleWithoutMovingExistingWindow()
    {
        var definition = Definition(); definition = new(new(definition.Session.Workspace, definition.Session.Camera, []));
        await using var f = await Fixture.Create(definition); f.Runtime.Windows = [Runtime(), Runtime(2)];
        await f.Coordinator.ManageNewAsync([new(2, 10, "fixture.exe", "fixture")], null, Token);
        await f.Engine.DrainAsync(Token); var sibling = f.Platform.Nodes[2].Bounds;
        var target = new VirtualRect(new(700, 300), new(300, 200));
        var result = await f.Coordinator.ManageNewAsync([new(1, 10, "fixture.exe", "fixture")], target, Token);
        await f.Engine.DrainAsync(Token);
        Assert.Equal(MotionOutcome.Applied, Assert.Single(result).Outcome);
        Assert.Equal(700, f.Platform.Nodes[1].Bounds.Left); Assert.Equal(300, f.Platform.Nodes[1].Bounds.Top);
        Assert.Equal(sibling, f.Platform.Nodes[2].Bounds);
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public MemoryPersistence Persistence { get; } = new();
        public ComposerStateStore Store { get; } = ManagementTests.Store();
        public ComposerController Controller { get; }
        public OverviewManagementTests.MultiPlatform Platform { get; } = new();
        public ManagementTests.Journal Journal { get; } = new([]);
        public WindowManagementEngine Engine { get; }
        public RuntimeSource Runtime { get; } = new();
        public Launcher Launcher { get; } = new();
        public WorkspaceCoordinator Coordinator { get; }
        internal Fixture(Action<ComposerStateStore, ComposerController>? beforeCoordinator = null)
        {
            Controller = new(Store); Engine = new(Controller, Store, Platform, Journal);
            beforeCoordinator?.Invoke(Store, Controller);
            Coordinator = new(Persistence, Store, Controller, Engine, Runtime, new WindowMatchingService(), Launcher, Platform.ReadTopology, TimeSpan.FromHours(1));
        }
        public static async Task<Fixture> Create(WorkspaceDefinition definition, Action<ComposerStateStore, ComposerController>? beforeCoordinator = null)
        {
            var f = new Fixture(beforeCoordinator); f.Persistence.Definitions[definition.Session.Workspace.Id] = definition; f.Persistence.Active = definition.Session.Workspace.Id;
            await f.Engine.InitializeAsync(Token); await f.Coordinator.InitializeAsync(Token); return f;
        }
        public async ValueTask DisposeAsync() { Persistence.Fail = false; await Coordinator.DisposeAsync(); await Engine.DisposeAsync(); Controller.Dispose(); }
    }
    internal sealed class RuntimeSource : IRuntimeWindowSource
    {
        public IReadOnlyList<RuntimeWindow> Windows = []; public int Reads;
        public Task<IReadOnlyList<RuntimeWindow>> ReadAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); Reads++; return Task.FromResult(Windows); }
    }
    internal sealed class Launcher : IApplicationLaunchService
    {
        public int Calls;
        public Func<WindowPlacement, LaunchPolicy, CancellationToken, Task<LaunchResult>> Action = (_, _, _) => Task.FromResult(new LaunchResult(LaunchStatus.Failed, 1));
        public Task<LaunchResult> LaunchAsync(WindowPlacement placement, LaunchPolicy policy, CancellationToken cancellationToken) { Calls++; return Action(placement, policy, cancellationToken); }
    }
    internal sealed class MemoryPersistence : IWorkspacePersistence
    {
        public Dictionary<Guid, WorkspaceDefinition> Definitions { get; } = [];
        public Dictionary<Guid, SavedLayout> Layouts { get; } = [];
        public Guid? Active; public int Writes; public bool Fail; public Action? BeforeSave;
        public WorkspaceUserSettings Settings = WorkspaceUserSettings.Default;
        public int SettingsWrites;
        public Func<CancellationToken, Task<WorkspaceUserSettings>>? ReadSettings;
        public Func<CancellationToken, Task>? BeforeSettingsSave;
        public Task<IReadOnlyList<WorkspaceIdentity>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WorkspaceIdentity>>(Definitions.Values.Select(value => value.Session.Workspace).ToArray());
        public Task<WorkspaceSession> GetAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken) => Task.FromResult(Definitions[workspace.Id].Session);
        public Task<WorkspaceSession?> GetLastActiveAsync(CancellationToken cancellationToken) => Task.FromResult(Active is { } id ? Definitions[id].Session : null);
        public Task<WorkspaceDefinition> LoadDefinitionAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken) => Task.FromResult(Definitions[workspace.Id]);
        public Task SaveAsync(WorkspaceSession session, CancellationToken cancellationToken) => SaveDefinitionAsync(new(session), false, cancellationToken);
        public Task SaveDefinitionAsync(WorkspaceDefinition definition, bool activate, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); BeforeSave?.Invoke(); if (Fail) throw new IOException("injected save failure"); Writes++; Definitions[definition.Session.Workspace.Id] = definition; if (activate) Active = definition.Session.Workspace.Id; return Task.CompletedTask; }
        public Task ActivateAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken) { Active = workspace.Id; return Task.CompletedTask; }
        public Task<WindowOperationResult> TransferWindowAsync(WorkspaceIdentity source, WorkspaceIdentity target, Guid windowId, CancellationToken cancellationToken) => Task.FromResult(new WindowOperationResult(windowId, WindowOperationStatus.Failed));
        public Task<IReadOnlyList<SavedLayout>> ListLayoutsAsync(Guid workspaceId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SavedLayout>>(Layouts.Values.Where(layout => layout.Definition.Session.Workspace.Id == workspaceId).ToArray());
        public Task<SavedLayout?> GetLayoutAsync(Guid layoutId, CancellationToken cancellationToken) => Task.FromResult(Layouts.GetValueOrDefault(layoutId));
        public Task SaveLayoutAsync(SavedLayout layout, CancellationToken cancellationToken) { Layouts[layout.Id] = layout; return Task.CompletedTask; }
        public Task<WorkspaceUserSettings> GetSettingsAsync(CancellationToken cancellationToken) => ReadSettings?.Invoke(cancellationToken) ?? Task.FromResult(Settings);
        public async Task SaveSettingsAsync(WorkspaceUserSettings settings, CancellationToken cancellationToken)
        { if (BeforeSettingsSave is { } before) await before(cancellationToken); SettingsWrites++; Settings = settings; }
    }
}
