using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Sessions;

/// <summary>Serial saved intent and restoration; runtime binding loss never deletes saved definitions.</summary>
public sealed partial class WorkspaceCoordinator : IWorkspaceRestoreService, IAsyncDisposable
{
    private readonly IWorkspacePersistence persistence;
    private readonly ComposerStateStore store;
    private readonly ComposerController controller;
    private readonly WindowManagementEngine engine;
    private readonly IRuntimeWindowSource runtime;
    private readonly IWindowMatchingService matcher;
    private readonly IApplicationLaunchService launcher;
    private readonly Func<DesktopTopology> topology;
    private readonly TimeSpan autosaveDelay;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly object pendingGate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<Guid, Guid> boundRuntime = [];
    private CancellationTokenSource? restoring;
    private bool initialized, disposed;
    private int suppressSnapshots;
    public WorkspaceCoordinator(IWorkspacePersistence persistence, ComposerStateStore store, ComposerController controller,
        WindowManagementEngine engine, IRuntimeWindowSource runtime, IWindowMatchingService matcher, IApplicationLaunchService launcher,
        Func<DesktopTopology> topology, TimeSpan? autosaveDelay = null)
    {
        this.persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        this.store = store ?? throw new ArgumentNullException(nameof(store)); this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine)); this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher)); this.launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        this.topology = topology ?? throw new ArgumentNullException(nameof(topology)); this.autosaveDelay = autosaveDelay ?? TimeSpan.FromMilliseconds(500);
        if (this.autosaveDelay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(autosaveDelay));
        latestIntent = controller.Snapshot; latestManagement = engine.Snapshot; previousMode = latestIntent.Mode;
        store.Changed += OnComposerChanged; engine.Changed += OnManagementChanged;
    }
    public WorkspaceDefinition? ActiveDefinition { get; private set; }
    public WorkspaceUserSettings Settings { get; private set; } = WorkspaceUserSettings.Default;
    public bool IsSettingsReady => Volatile.Read(ref initialized) && !disposed;
    public string? LastError { get; private set; }
    public WorkspaceRestoreResult? LastRestoreResult { get; private set; }
    public bool IsRestoring { get; private set; }
    public bool HandlesRecoveryInternally => Volatile.Read(ref suppressSnapshots) != 0;
    public event EventHandler? Changed;
    private void Publish()
    {
        if (Changed is not { } observers) return;
        foreach (EventHandler observer in observers.GetInvocationList()) try { observer(this, EventArgs.Empty); } catch (Exception) { }
    }
    private async Task<T> Serialized<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ObjectDisposedException.ThrowIf(disposed, this); return await action().ConfigureAwait(false); }
        finally { serial.Release(); }
    }
    private Task Serialized(Func<Task> action, CancellationToken cancellationToken) => Serialized(async () => { await action().ConfigureAwait(false); return true; }, cancellationToken);
    public Task InitializeAsync(CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        if (initialized) return;
        Settings = await persistence.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        var saved = await persistence.GetLastActiveAsync(cancellationToken).ConfigureAwait(false);
        ActiveDefinition = saved is null ? new(controller.Snapshot.Session) : await persistence.LoadDefinitionAsync(saved.Workspace, cancellationToken).ConfigureAwait(false);
        if (saved is null) await persistence.SaveDefinitionAsync(ActiveDefinition, true, cancellationToken).ConfigureAwait(false);
        initialized = true; LastError = null; Publish();
    }, cancellationToken);
    private void RequireInitialized() { if (!initialized || ActiveDefinition is null) throw new InvalidOperationException("Workspace persistence has not initialized."); }
    public Task<IReadOnlyList<WorkspaceIdentity>> ListWorkspacesAsync(CancellationToken cancellationToken = default) => persistence.ListAsync(cancellationToken);
    public Task<IReadOnlyList<SavedLayout>> ListLayoutsAsync(CancellationToken cancellationToken = default) =>
        ActiveDefinition is { } definition ? persistence.ListLayoutsAsync(definition.Session.Workspace.Id, cancellationToken) : Task.FromResult<IReadOnlyList<SavedLayout>>([]);
    public Task<IReadOnlyList<RuntimeWindow>> GetRuntimeWindowsAsync(CancellationToken cancellationToken = default) => runtime.ReadAsync(cancellationToken);
    public Task SaveSettingsAsync(WorkspaceUserSettings settings, CancellationToken cancellationToken = default)
    {
        // Reject at admission as well as execution: a pending caller may hold stale startup defaults.
        RequireInitialized();
        return Serialized(async () =>
        {
            RequireInitialized(); ArgumentNullException.ThrowIfNull(settings);
            await persistence.SaveSettingsAsync(settings, cancellationToken).ConfigureAwait(false);
            Settings = settings; LastError = null; Publish();
        }, cancellationToken);
    }
    public Task<WorkspaceIdentity> CreateWorkspaceAsync(string name, CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized(); await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), name); var definition = new WorkspaceDefinition(new(workspace, PerMonitorCamera.Default, []));
        Interlocked.Increment(ref suppressSnapshots);
        try
        {
            var switched = await engine.SwitchWorkspaceAsync(definition.Session, cancellationToken).ConfigureAwait(false);
            if (!switched.Applied) throw new InvalidOperationException(switched.RejectionReason ?? "Workspace switch is blocked.");
            await persistence.SaveDefinitionAsync(definition, true, cancellationToken).ConfigureAwait(false);
            ActiveDefinition = definition; boundRuntime.Clear(); CaptureIntent(controller.Snapshot, engine.Snapshot); await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
            Publish(); return workspace;
        }
        finally { Interlocked.Decrement(ref suppressSnapshots); }
    }, cancellationToken);
    public Task<SavedLayout> SaveLayoutAsync(string name, CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized(); await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
        var layout = new SavedLayout(Guid.NewGuid(), name, ActiveDefinition!, DateTimeOffset.UtcNow);
        await persistence.SaveLayoutAsync(layout, cancellationToken).ConfigureAwait(false); Publish(); return layout;
    }, cancellationToken);
    public Task ConfigureWindowAsync(Guid windowId, WindowMatchRule rule, bool autoLaunch, LaunchProfile? profile, CancellationToken cancellationToken = default) => Serialized(async () =>
    {
        RequireInitialized(); ArgumentNullException.ThrowIfNull(rule);
        if (controller.Snapshot.Mode != ComposerMode.Normal) throw new InvalidOperationException("Finish the current operation or Recovery before editing a saved rule.");
        await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
        var active = ActiveDefinition!; var source = active.Session.Windows.SingleOrDefault(window => window.Id == windowId) ?? throw new KeyNotFoundException("Saved window is missing.");
        var configured = new WindowPlacement(source.Id, source.WorkspaceId, rule, source.Bounds, source.State, source.PinState, autoLaunch, profile);
        var updated = new WorkspaceDefinition(active.Session.WithWindow(configured), active.MonitorPins);
        while (true)
        {
            var live = controller.Snapshot;
            if (live.Mode != ComposerMode.Normal) throw new InvalidOperationException("Saved rule editing was superseded by another operation.");
            if (live.Session.Workspace.Id != source.WorkspaceId) break;
            var placement = live.Session.Windows.SingleOrDefault(window => window.Id == windowId); if (placement is null) break;
            var replacement = new WindowPlacement(placement.Id, placement.WorkspaceId, rule, placement.Bounds, placement.State, placement.PinState, autoLaunch, profile);
            if (controller.Dispatch(new ReplaceManagedWindows(live.Version, source.WorkspaceId, live.Session.Windows.Select(window => window.Id == windowId ? replacement : window).ToArray())).Applied) break;
        }
        ActiveDefinition = updated;
        lock (pendingGate)
        {
            // Keep an explicit metadata edit in the saved intent even if its HWND closed,
            // or Overview/Recovery began immediately after the accepted controller commit.
            if (latestIntent.Session.Workspace.Id == source.WorkspaceId && latestIntent.Session.Windows.SingleOrDefault(window => window.Id == windowId) is { } intentWindow)
            {
                var replacement = new WindowPlacement(intentWindow.Id, intentWindow.WorkspaceId, rule, intentWindow.Bounds, intentWindow.State, intentWindow.PinState, autoLaunch, profile);
                latestIntent = latestIntent with { Session = latestIntent.Session.WithWindow(replacement) };
            }
            generation++;
        }
        try
        {
            if (latestIntent.Session.Workspace.Id == source.WorkspaceId) await SaveIntentAsync(cancellationToken).ConfigureAwait(false);
            else await persistence.SaveDefinitionAsync(updated, true, cancellationToken).ConfigureAwait(false);
            LastError = null; Publish();
        }
        catch (Exception error) { LastError = error.Message; Publish(); throw; }
    }, cancellationToken);
    public void CancelRestore()
    {
        CancellationTokenSource? current; lock (pendingGate) current = restoring;
        try { current?.Cancel(); } catch (ObjectDisposedException) { }
    }
    public async ValueTask DisposeAsync()
    {
        CancelRestore(); Exception? failure = null;
        await serial.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            try { if (initialized) await SaveIntentAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
            finally { disposed = true; store.Changed -= OnComposerChanged; engine.Changed -= OnManagementChanged; lifetime.Cancel(); }
        }
        finally { serial.Release(); }
        Task current; lock (pendingGate) current = autosaveWorker;
        try { await current.ConfigureAwait(false); } catch (OperationCanceledException) { }
        lifetime.Dispose(); if (failure is not null) throw failure;
    }
}
