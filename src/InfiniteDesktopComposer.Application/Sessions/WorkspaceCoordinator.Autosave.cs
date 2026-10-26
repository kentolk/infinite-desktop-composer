using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Sessions;

public sealed partial class WorkspaceCoordinator
{
    private ComposerSnapshot latestIntent;
    private ManagementSnapshot latestManagement;
    private ComposerMode previousMode;
    private bool ignoreEmptyCleanup, autosaveRunning;
    private long generation, savedGeneration;
    private long observedVersion = -1;
    private Task autosaveWorker = Task.CompletedTask;
    private void OnComposerChanged(object? sender, ComposerSnapshot snapshot)
    {
        lock (pendingGate)
        {
            if (snapshot.Version <= observedVersion) return;
            observedVersion = snapshot.Version;
            var cleanup = previousMode == ComposerMode.Recovery && snapshot.Mode == ComposerMode.Normal && snapshot.Session.Windows.Count == 0;
            previousMode = snapshot.Mode;
            if (cleanup) { ignoreEmptyCleanup = true; return; }
            if (snapshot.Session.Windows.Count > 0) ignoreEmptyCleanup = false;
            if (!initialized || disposed || IsRestoring || Volatile.Read(ref suppressSnapshots) != 0 || ignoreEmptyCleanup ||
                snapshot.LastCancellation == InputCancelReason.Shutdown || snapshot.Mode is not (ComposerMode.Normal or ComposerMode.Panning or ComposerMode.Inertia) ||
                snapshot.Session.Workspace.Id != ActiveDefinition?.Session.Workspace.Id) return;
            latestIntent = snapshot; generation++; QueueAutosaveLocked();
        }
    }
    private void OnManagementChanged(object? sender, ManagementSnapshot snapshot)
    {
        lock (pendingGate)
        {
            if (!initialized || disposed || IsRestoring || Volatile.Read(ref suppressSnapshots) != 0 || ignoreEmptyCleanup || snapshot.State is not (ManagementState.Ready or ManagementState.Managing)) return;
            latestManagement = snapshot; generation++; QueueAutosaveLocked();
        }
    }
    private void CaptureIntent(ComposerSnapshot snapshot, ManagementSnapshot management)
    {
        lock (pendingGate) { latestIntent = snapshot; latestManagement = management; observedVersion = Math.Max(observedVersion, snapshot.Version); previousMode = snapshot.Mode; ignoreEmptyCleanup = false; generation++; }
    }
    private void CaptureIntentIfCurrent()
    {
        var live = controller.Snapshot;
        if (live.Mode is ComposerMode.Normal or ComposerMode.Panning or ComposerMode.Inertia && live.Session.Workspace.Id == ActiveDefinition?.Session.Workspace.Id)
            CaptureIntent(live, engine.Snapshot);
    }
    private void QueueAutosaveLocked()
    {
        if (autosaveRunning) return; autosaveRunning = true; autosaveWorker = Task.Run(AutosaveLoopAsync);
    }
    private async Task AutosaveLoopAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(autosaveDelay, lifetime.Token).ConfigureAwait(false);
                await serial.WaitAsync(lifetime.Token).ConfigureAwait(false);
                try { if (!disposed && initialized) await SaveIntentAsync(lifetime.Token).ConfigureAwait(false); }
                finally { serial.Release(); }
                lock (pendingGate) if (generation <= savedGeneration) { autosaveRunning = false; return; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { LastError = error.Message; Publish(); }
        finally { lock (pendingGate) autosaveRunning = false; }
    }
    public Task SaveCurrentAsync(CancellationToken cancellationToken = default) => FlushAsync(cancellationToken);
    public Task FlushAsync(CancellationToken cancellationToken = default) => Serialized(async () =>
    { RequireInitialized(); await SaveIntentAsync(cancellationToken).ConfigureAwait(false); }, cancellationToken);
    private async Task SaveIntentAsync(CancellationToken cancellationToken)
    {
        if (ActiveDefinition is not { } active) return;
        ComposerSnapshot intent; ManagementSnapshot management; long captured;
        lock (pendingGate) { intent = latestIntent; management = latestManagement; captured = generation; }
        if (captured <= savedGeneration || intent.Session.Workspace.Id != active.Session.Workspace.Id) return;
        var windows = active.Session.Windows.ToDictionary(window => window.Id);
        foreach (var window in intent.Session.Windows) windows[window.Id] = window;
        var pins = active.MonitorPins.ToDictionary(pin => pin.WindowId);
        foreach (var id in management.ManagedWindowIds) pins.Remove(id);
        foreach (var pin in management.MonitorPins) if (management.ManagedWindowIds.Contains(pin.WindowId)) pins[pin.WindowId] = pin;
        var compatible = pins.Values.Where(pin => windows.TryGetValue(pin.WindowId, out var window) &&
            (pin.Suspended ? window.PinState is null : window.PinState is { } state && (state.MonitorId is null || state.MonitorId == pin.Anchor.MonitorId))).ToArray();
        var merged = new WorkspaceDefinition(new(active.Session.Workspace, intent.Session.Camera, windows.Values), compatible);
        try
        {
            await persistence.SaveDefinitionAsync(merged, true, cancellationToken).ConfigureAwait(false);
            ActiveDefinition = merged; lock (pendingGate) savedGeneration = Math.Max(savedGeneration, captured);
            LastError = null; Publish();
        }
        catch (Exception error) { LastError = error.Message; Publish(); throw; }
    }
}
