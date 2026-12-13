using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

/// <summary>One mutation gate protects native calls and durable recovery obligations. Camera admission has one latest slot.</summary>
public sealed partial class WindowManagementEngine : IAsyncDisposable
{
    private readonly ComposerController controller;
    private readonly ComposerStateStore store;
    private readonly IWindowMotionPlatform platform;
    private readonly IRecoveryJournal journal;
    private readonly SemaphoreSlim mutation = new(1, 1);
    private readonly object queueGate = new();
    private readonly Dictionary<Guid, NativeWindowIdentity> bindings = [];
    private sealed record Observation(PixelRect Bounds, CameraState Camera, SavedWindowState State, bool HasNormal);
    private readonly Dictionary<Guid, Observation> observations = [];

    /// <summary>The stable identity of the monitor that best contains a virtual-plane rectangle.</summary>
    private static string? HostKeyOf(PixelRect bounds, DesktopTopology topology)
    {
        string? best = null; var bestArea = 0.0; var bestPrimary = false;
        foreach (var monitor in topology.Monitors)
        {
            var area = Math.Max(0, Math.Min(bounds.Right, monitor.Bounds.Right) - Math.Max(bounds.Left, monitor.Bounds.Left)) *
                Math.Max(0, Math.Min(bounds.Bottom, monitor.Bounds.Bottom) - Math.Max(bounds.Top, monitor.Bounds.Top));
            if (area > bestArea || area == bestArea && monitor.IsPrimary && !bestPrimary)
            { bestArea = area; best = monitor.PersistentId ?? monitor.RuntimeId; bestPrimary = monitor.IsPrimary; }
        }
        return best;
    }
    private static CameraState CameraFor(PerMonitorCamera cameras, string? monitorKey) =>
        monitorKey is null ? cameras.Fallback : cameras[monitorKey];
    private RecoveryDocument? document;
    private bool initialized, startup, startupConfirmed, journalBlocked, unreadable, closed;
    private int recovery;
    private long epoch, queuedVersion = -1, appliedVersion = -1;
    private (ComposerSnapshot Snapshot, long Epoch)? pending;
    private Task worker = Task.CompletedTask;
    private bool workerActive;
    private bool lifecyclePending;
    private readonly IWindowLifecycleSource? lifecycleSource;
    private ManagementSnapshot snapshot = new(ManagementState.Initializing, [], [], 0);

    public WindowManagementEngine(ComposerController controller, ComposerStateStore store, IWindowMotionPlatform platform, IRecoveryJournal journal, IWindowLifecycleSource? lifecycleSource = null,
        IPhantomActivationService? phantomActivation = null, IWindowTitleSource? windowTitles = null)
    {
        this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.platform = platform ?? throw new ArgumentNullException(nameof(platform));
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        this.lifecycleSource = lifecycleSource;
        this.phantomActivation = phantomActivation;
        this.windowTitles = windowTitles;
        if (lifecycleSource is not null) lifecycleSource.Invalidated += OnLifecycleInvalidated;
        store.Changed += OnChanged;
    }
    public ManagementSnapshot Snapshot => Volatile.Read(ref snapshot);
    public bool IsRecoveryPending => Volatile.Read(ref recovery) != 0;
    public event EventHandler<ManagementSnapshot>? Changed;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (initialized || closed) return;
            initialized = true;
            try
            {
                var read = await journal.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (read.Kind is JournalReadKind.Unreadable or JournalReadKind.UnsupportedVersion || read.Kind == JournalReadKind.Valid && read.Document is null)
                { unreadable = true; Block(read.Message ?? "Recovery journal cannot be safely read."); return; }
                document = read.Document;
                startup = document?.PendingEntries.Count > 0;
                if (startup) { RequestRecovery(); Publish(ManagementState.RecoveryRequired, [], "Confirm recovery of the previous session."); }
                else Publish(ManagementState.Ready, []);
                if (lifecycleSource is not null)
                {
                    try { await lifecycleSource.StartAsync(cancellationToken).ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        RequestRecovery();
                        Publish(ManagementState.RecoveryRequired, [], "Window event source unavailable: " + ex.Message);
                    }
                }
            }
            catch (Exception ex) { unreadable = true; Block(ex.Message); }
        }
        finally { mutation.Release(); }
    }

    public async Task<IReadOnlyList<MotionResult>> ManageAsync(IReadOnlyList<WindowSelection> selections, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selections);
        var selectionCopy = selections.ToArray();
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        var captured = new List<(Guid Id, CapturedWindow Window)>();
        var durable = false;
        try
        {
            var live = controller.Snapshot;
            if (!CanManage(live)) return [new(Guid.Empty, MotionOutcome.Blocked, "Management is blocked.")];
            var workspace = live.Session.Workspace.Id;
            var results = new List<MotionResult>();
            // A failed restoration may have a durable nonce without an active binding.
            // That HWND remains reserved until its original obligation is resolved.
            var handles = bindings.Values.Select(i => i.HandleValue)
                .Concat(document?.PendingEntries.Select(entry => entry.Identity.HandleValue) ?? []).ToHashSet();
            foreach (var selection in selectionCopy)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (selection is null) { results.Add(new(Guid.Empty, MotionOutcome.Ineligible, "Missing selection.")); continue; }
                if (!handles.Add(selection.HandleValue)) { results.Add(new(bindings.FirstOrDefault(b => b.Value.HandleValue == selection.HandleValue).Key, MotionOutcome.Blocked, "Window already managed, selected, or awaiting original recovery.")); continue; }
                CaptureResult capture;
                try { capture = platform.Capture(selection); }
                catch (Exception ex) { results.Add(new(Guid.Empty, MotionOutcome.NativeFailure, ex.Message)); continue; }
                if (capture.Outcome != MotionOutcome.Applied || capture.Window is null)
                { results.Add(new(Guid.Empty, capture.Outcome, capture.Message, capture.NativeError)); continue; }
                captured.Add((Guid.NewGuid(), capture.Window));
            }
            if (captured.Count == 0) { Publish(CurrentState(), results); return results.AsReadOnly(); }
            var original = document is { PendingEntries.Count: > 0 } ? document : new RecoveryDocument(1, Guid.NewGuid(), workspace, DateTimeOffset.UtcNow, live.Session.Camera.Fallback, []);
            var updated = CopyDocument(original, original.PendingEntries.Concat(captured.Select(c => new RecoveryEntry(c.Id, c.Window.Identity, c.Window.ScreenBounds, c.Window.Placement, c.Window.State))));
            try { await journal.WriteAsync(updated, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex)
            {
                foreach (var c in captured) ReleaseIdentitySafely(c.Window.Identity);
                Block(ex.Message); return captured.Select(c => new MotionResult(c.Id, MotionOutcome.JournalFailure, ex.Message)).ToArray();
            }
            // From this point every captured identity has a durable obligation, even if CAS/admission loses a race.
            document = updated;
            durable = true;
            foreach (var c in captured) bindings.Add(c.Id, c.Window.Identity);
            while (true)
            {
                live = controller.Snapshot;
                if (!CanManage(live) || live.Session.Workspace.Id != workspace)
                { RequestRecovery(); Publish(ManagementState.RecoveryRequired, results, "Management changed while journaling; restore is required."); return [new(Guid.Empty, MotionOutcome.Blocked)]; }
                var additions = new List<WindowPlacement>();
                foreach (var c in captured)
                {
                    if (!TryPlacement(c.Id, workspace, c.Window, live.Session.Camera.Fallback, out var placement))
                    {
                        var failure = new MotionResult(c.Id, MotionOutcome.Unrepresentable, "Actual bounds cannot be represented at the current camera; restore is required.");
                        RequestRecovery(); Publish(ManagementState.RecoveryRequired, [failure]); return [failure];
                    }
                    additions.Add(placement!);
                }
                var windows = live.Session.Windows.Concat(additions).ToArray();
                if (controller.Dispatch(new ReplaceManagedWindows(live.Version, workspace, windows)).Applied)
                {
                    foreach (var c in captured) observations[c.Id] = new(c.Window.ScreenBounds, live.Session.Camera.Fallback, c.Window.State, c.Window.State == SavedWindowState.Normal);
                    break;
                }
            }
            results.AddRange(captured.Select(c => new MotionResult(c.Id, c.Window.State == SavedWindowState.Normal ? MotionOutcome.Applied : MotionOutcome.NonNormal)));
            Publish(ManagementState.Managing, results);
            return results.AsReadOnly();
        }
        catch
        {
            if (!durable) foreach (var entry in captured) ReleaseIdentitySafely(entry.Window.Identity);
            else { RequestRecovery(); Publish(ManagementState.RecoveryRequired, [], "Managed transaction interrupted; restore is required."); }
            throw;
        }
        finally { mutation.Release(); }
    }

    public async Task<MotionResult> SetPinnedAsync(Guid windowId, bool pinned, CancellationToken cancellationToken = default)
    {
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var live = controller.Snapshot;
                if (!CanManage(live) || !bindings.TryGetValue(windowId, out var identity)) return new(windowId, MotionOutcome.Blocked);
                var placement = live.Session.Windows.FirstOrDefault(w => w.Id == windowId);
                if (placement is null) return new(windowId, MotionOutcome.NotFound);
                if ((placement.PinState is not null) == pinned)
                {
                    // Explicit unpin also cancels a return suspended by a disconnected monitor.
                    if (!pinned) { ForgetMonitorPin(windowId); Publish(CurrentState(), []); }
                    return new(windowId, MotionOutcome.Applied);
                }
                WindowPlacement? changed;
                CapturedWindow? pinnedObservation = null;
                MonitorPinAnchor? pinnedAnchor = null;
                var topology = platform.ReadTopology();
                CameraState hostCamera;
                if (pinned)
                {
                    var observed = platform.Observe(identity);
                    if (observed.Outcome != MotionOutcome.Applied || observed.Window is null) return new(windowId, observed.Outcome, observed.Message, observed.NativeError);
                    pinnedObservation = observed.Window;
                    hostCamera = CameraFor(live.Session.Camera, HostKeyOf(pinnedObservation.ScreenBounds, topology));
                    if (!TryRebase(placement, observed.Window, hostCamera, out var actual)) return new(windowId, MotionOutcome.Unrepresentable);
                    if (observed.Window.State != SavedWindowState.Normal) return new(windowId, MotionOutcome.NonNormal);
                    MonitorPinGeometry.TryCapture(pinnedObservation.ScreenBounds, topology, out pinnedAnchor);
                    if (!WindowPinningGeometry.TryPin(actual!, hostCamera, pinnedAnchor?.MonitorId, out changed)) return new(windowId, MotionOutcome.Unrepresentable);
                }
                else
                {
                    var pinKey = placement.PinState is { } pin ? topology.Monitors.FirstOrDefault(m => m.PersistentId == pin.MonitorId)?.PersistentId ?? pin.MonitorId : null;
                    hostCamera = CameraFor(live.Session.Camera, pinKey);
                    if (!WindowPinningGeometry.TryUnpin(placement, hostCamera, out changed)) return new(windowId, MotionOutcome.Unrepresentable);
                }
                if (Volatile.Read(ref recovery) != 0) return new(windowId, MotionOutcome.Blocked);
                if (!controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id, live.Session.Windows.Select(w => w.Id == windowId ? changed! : w).ToArray())).Applied) continue;
                ForgetMonitorPin(windowId);
                if (pinnedAnchor is not null) monitorPins[windowId] = pinnedAnchor;
                if (pinnedObservation is not null) observations[windowId] = new(pinnedObservation.ScreenBounds, hostCamera, pinnedObservation.State, pinnedObservation.State == SavedWindowState.Normal);
                else if (observations.TryGetValue(windowId, out var previous)) observations[windowId] = previous with { Camera = hostCamera };
                var result = new MotionResult(windowId, MotionOutcome.Applied);
                Publish(CurrentState(), [result]); return result;
            }
        }
        finally { mutation.Release(); }
    }

    public void RequestRecovery()
    {
        Interlocked.Exchange(ref recovery, 1);
        Interlocked.Increment(ref epoch);
    }

    public async Task<IReadOnlyList<MotionResult>> RestoreAsync(bool confirmStartupRecovery = false, CancellationToken cancellationToken = default)
    {
        RequestRecovery();
        await mutation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!initialized || closed || unreadable || startup && !startupConfirmed && !confirmStartupRecovery)
                return [new(Guid.Empty, MotionOutcome.Blocked, startup ? "Startup recovery requires confirmation." : "Recovery journal is blocked.")];
            if (startup && confirmStartupRecovery) startupConfirmed = true;
            controller.Dispatch(new RequestRecovery());
            Publish(ManagementState.Recovering, []);
            var before = document;
            if (before is null || before.PendingEntries.Count == 0) { Complete(before); return []; }
            var topology = platform.ReadTopology();
            var results = new List<MotionResult>();
            var closedLifetimes = new HashSet<Guid>();
            foreach (var entry in before.PendingEntries)
            {
                // A cancelled caller never cancels an already entered native restoration or its acknowledgement.
                try
                {
                    var verifiedClosed = platform is IWindowLifetimeVerifier verifier && verifier.IsLifetimeClosed(entry.Identity);
                    if (verifiedClosed)
                    {
                        closedLifetimes.Add(entry.WindowId);
                        results.Add(new(entry.WindowId, MotionOutcome.NotFound, "Original window is confirmed closed; recovery obligation acknowledged."));
                        continue;
                    }
                    var result = topology.Monitors.Count == 0 ? new MotionResult(entry.WindowId, MotionOutcome.NoMonitors) : platform.Restore(entry, topology, startup);
                    results.Add(result);
                    // Destruction can race a native restore. Missing identity alone is never closure proof.
                    if (result.Outcome is MotionOutcome.NotFound or MotionOutcome.IdentityMismatch &&
                        platform is IWindowLifetimeVerifier afterRestore && afterRestore.IsLifetimeClosed(entry.Identity))
                        closedLifetimes.Add(entry.WindowId);
                }
                catch (Exception ex) { results.Add(new(entry.WindowId, MotionOutcome.NativeFailure, ex.Message)); }
            }
            var restored = results.Where(r => r.Outcome == MotionOutcome.Applied).Select(r => r.WindowId).ToHashSet();
            restored.UnionWith(closedLifetimes);
            var after = CopyDocument(before, before.PendingEntries.Where(e => !restored.Contains(e.WindowId)));
            try { await journal.WriteAsync(after, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { Block(ex.Message); return results.Append(new MotionResult(Guid.Empty, MotionOutcome.JournalFailure, ex.Message)).ToArray(); }
            document = after;
            journalBlocked = false;
            foreach (var entry in before.PendingEntries.Where(e => restored.Contains(e.WindowId)))
            { ReleaseIdentitySafely(entry.Identity); bindings.Remove(entry.WindowId); observations.Remove(entry.WindowId); ForgetMonitorPin(entry.WindowId); }
            if (after.PendingEntries.Count == 0) Complete(before, results);
            else Publish(ManagementState.RecoveryRequired, results, "Some windows remain unresolved; retry recovery.");
            return results.AsReadOnly();
        }
        finally { mutation.Release(); }
    }

    private void Complete(RecoveryDocument? original, IReadOnlyList<MotionResult>? results = null)
    {
        while (true)
        {
            var live = controller.Snapshot;
            if (live.Mode != ComposerMode.Recovery) { controller.Dispatch(new RequestRecovery()); continue; }
            var camera = original?.WorkspaceId == live.Session.Workspace.Id ? original.OriginalCamera : live.Session.Camera.Fallback;
            if (controller.Dispatch(new FinishManagedRecovery(live.Version, live.Session.Workspace.Id, camera)).Applied) break;
        }
        startup = false;
        journalBlocked = false;
        Interlocked.Exchange(ref recovery, 0);
        Publish(ManagementState.Ready, results ?? []);
    }

    private void OnChanged(object? sender, ComposerSnapshot value)
    {
        if (document is { PendingEntries.Count: > 0 } saved && value.Session.Workspace.Id != saved.WorkspaceId)
            Interlocked.Increment(ref epoch);
        lock (queueGate)
        {
            if (closed || value.Version <= queuedVersion) return;
            queuedVersion = value.Version;
            pending = (value, Volatile.Read(ref epoch));
            if (workerActive) return;
            workerActive = true;
            worker = Task.Run(ProcessAsync);
        }
    }

    private async Task ProcessAsync()
    {
        var retryCurrent = false;
        while (true)
        {
            (ComposerSnapshot Snapshot, long Epoch) work;
            bool lifecycle;
            lock (queueGate)
            {
                if (pending is { } next) { work = next; pending = null; retryCurrent = false; }
                else if (lifecyclePending || retryCurrent) { work = (controller.Snapshot, Volatile.Read(ref epoch)); retryCurrent = false; }
                else { workerActive = false; return; }
                lifecycle = lifecyclePending; lifecyclePending = false;
            }
            await mutation.WaitAsync().ConfigureAwait(false);
            try
            {
                var live = controller.Snapshot;
                if (!CanManage(live) || work.Epoch != Volatile.Read(ref epoch) || !lifecycle && live.Version <= appliedVersion) continue;
                if (lifecycle) await RetireClosedObligationsAsync().ConfigureAwait(false);
                if (!CanManage(controller.Snapshot) || bindings.Count == 0) continue;
                PruneMonitorPins(live);
                var topology = platform.ReadTopology();
                var moves = new List<NativeMove>(); var results = new List<MotionResult>();
                var rebasedFrame = false;
                var confirmed = new Dictionary<Guid, Observation>();
                foreach (var placement in live.Session.Windows)
                {
                    if (!bindings.TryGetValue(placement.Id, out var identity)) continue;
                    var observed = platform.Observe(identity);
                    if (observed.Outcome != MotionOutcome.Applied || observed.Window is null)
                    {
                        results.Add(new(placement.Id, observed.Outcome, observed.Message, observed.NativeError));
                        if (observed.Outcome is MotionOutcome.NotFound or MotionOutcome.IdentityMismatch &&
                            await TryDropBindingAsync(live, placement.Id, identity).ConfigureAwait(false)) { rebasedFrame = true; break; }
                        continue;
                    }
                    var actual = observed.Window;
                    // A visible origin no longer needs its minimized placeholder.
                    if (actual.State != SavedWindowState.Minimized) CleanupPhantomOnVisible(placement.Id);
                    var hostCamera = CameraFor(live.Session.Camera, HostKeyOf(actual.ScreenBounds, topology));
                    observations.TryGetValue(placement.Id, out var previous);
                    if (ReconcileMonitorPin(live, placement, identity, actual, topology, work.Epoch, results, out var skipWindow))
                    { rebasedFrame = true; break; }
                    if (skipWindow) continue;
                    if (actual.State != SavedWindowState.Normal)
                    {
                        if (actual.State == SavedWindowState.Minimized) RecordPhantomMinimized(placement, identity);
                        if (placement.State != actual.State && TryReplace(live, placement.WithState(actual.State)))
                        {
                            observations[placement.Id] = new(previous?.Bounds ?? actual.ScreenBounds, hostCamera, actual.State, previous?.HasNormal ?? false);
                            Publish(CurrentState(), []);
                            rebasedFrame = true; break;
                        }
                        confirmed[placement.Id] = new(previous?.Bounds ?? actual.ScreenBounds, hostCamera, actual.State, previous?.HasNormal ?? false);
                        results.Add(new(placement.Id, MotionOutcome.NonNormal)); continue;
                    }
                    if (placement.State != SavedWindowState.Normal || previous is not null &&
                        (previous.State != SavedWindowState.Normal || previous.Bounds != actual.ScreenBounds))
                    {
                        // The first Normal enrollment retains its existing no-jump contract.
                        // Later external geometry uses the last physical anchor, retaining the pending pan.
                        var anchor = previous is { HasNormal: true } ? previous.Camera : hostCamera;
                        if (!TryRebase(placement, actual, anchor, out var rebased))
                        { results.Add(new(placement.Id, MotionOutcome.Unrepresentable)); continue; }
                        if (placement.PinState is { } pin)
                        {
                            MonitorPinGeometry.TryCapture(actual.ScreenBounds, topology, out var actualMonitor);
                            rebased = rebased!.Pin(new(new(actual.ScreenBounds.Left, actual.ScreenBounds.Top), actualMonitor?.MonitorId ?? pin.MonitorId));
                        }
                        if (CanManage(controller.Snapshot) && work.Epoch == Volatile.Read(ref epoch))
                        {
                            if (controller.Dispatch(new ReplaceManagedWindows(live.Version, live.Session.Workspace.Id,
                                live.Session.Windows.Select(w => w.Id == placement.Id ? rebased! : w).ToArray())).Applied) {
                            observations[placement.Id] = new(actual.ScreenBounds, anchor, SavedWindowState.Normal, true);
                            if (rebased!.PinState is not null && !MonitorPinGeometry.TryCapture(actual.ScreenBounds, topology, out _))
                            {
                                monitorPins.Remove(placement.Id);
                                monitorRecapture.Add(placement.Id);
                            }
                            else UpdateMonitorAnchor(rebased!, actual.ScreenBounds, topology);
                            Publish(CurrentState(), []);
                            }
                            else retryCurrent = true;
                        }
                        // Retry from a fresh snapshot after either CAS result; no stale sibling motion.
                        rebasedFrame = true;
                        break;
                    }
                    if (placement.PinState is not null)
                    { confirmed[placement.Id] = new(actual.ScreenBounds, hostCamera, SavedWindowState.Normal, true); continue; }
                    var projection = WindowProjector.Project(placement, hostCamera, topology);
                    PixelRect? target = projection.NativeBounds;
                    if (projection.Status == WindowProjectionStatus.NoMonitors) { results.Add(new(placement.Id, MotionOutcome.NoMonitors)); continue; }
                    if (target is null || !Bounded(target.Value)) target = Parking(actual.ScreenBounds, topology);
                    if (target is null) { results.Add(new(placement.Id, MotionOutcome.NoParkingSlot)); continue; }
                    if (target.Value != actual.ScreenBounds) moves.Add(new(placement.Id, identity, target.Value));
                    else confirmed[placement.Id] = new(actual.ScreenBounds, hostCamera, SavedWindowState.Normal, true);
                }
                if (rebasedFrame) continue;
                // Recheck live authority immediately before the synchronous native barrier.
                var final = controller.Snapshot;
                if (!CanManage(final) || final.Version != live.Version || work.Epoch != Volatile.Read(ref epoch)) continue;
                foreach (var item in confirmed) observations[item.Key] = item.Value;
                if (moves.Count != 0)
                {
                    var acknowledgments = platform.MoveBatch(moves.AsReadOnly(), CancellationToken.None);
                    results.AddRange(acknowledgments);
                    foreach (var ack in acknowledgments)
                        // Verification failure can still report validated actual geometry. Remember
                        // that physical observation without changing the desired world rectangle:
                        // a partial self-move must not be mistaken for an external restore next frame.
                        if (ack.ObservedBounds is { IsUsable: true } bounds &&
                            moves.Any(m => m.WindowId == ack.WindowId &&
                                (ack.Outcome == MotionOutcome.Applied && m.Target == bounds || ack.Outcome == MotionOutcome.VerificationFailed)))
                            observations[ack.WindowId] = new(bounds, CameraFor(live.Session.Camera, HostKeyOf(bounds, topology)), SavedWindowState.Normal, true);
                }
                appliedVersion = live.Version;
                if (results.Count != 0) Publish(CurrentState(), results);
            }
            catch (Exception ex) { RequestRecovery(); Publish(ManagementState.RecoveryRequired, [new(Guid.Empty, MotionOutcome.NativeFailure, ex.Message)]); }
            finally { mutation.Release(); }
        }
    }

    public async Task DrainAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task current; lock (queueGate) current = worker;
            await current.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (queueGate) if (!workerActive && pending is null && !lifecyclePending) return;
        }
    }

    private bool CanManage(ComposerSnapshot live) => initialized && !closed && !journalBlocked && !startup && Volatile.Read(ref recovery) == 0
        && live.Mode is ComposerMode.Normal or ComposerMode.Panning or ComposerMode.Inertia
        && (document is not { PendingEntries.Count: > 0 } || document.WorkspaceId == live.Session.Workspace.Id);
    private ManagementState CurrentState() => journalBlocked ? ManagementState.JournalBlocked : Volatile.Read(ref recovery) != 0 ? ManagementState.RecoveryRequired : bindings.Count == 0 ? ManagementState.Ready : ManagementState.Managing;
    private void Block(string message) { journalBlocked = true; RequestRecovery(); Publish(ManagementState.JournalBlocked, [], message); }
    private void Publish(ManagementState state, IReadOnlyList<MotionResult> results, string? message = null)
    {
        var value = new ManagementSnapshot(state, bindings.Keys.ToArray(), results, document?.PendingEntries.Count ?? 0, message,
            suspendedPins.Select(p => new SuspendedMonitorPin(p.Key, p.Value.MonitorId)).ToArray(),
            monitorPins.Select(p => new Persistence.SavedMonitorPin(p.Key, p.Value, false))
                .Concat(suspendedPins.Select(p => new Persistence.SavedMonitorPin(p.Key, p.Value, true))).ToArray());
        Volatile.Write(ref snapshot, value);
        if (Changed is not { } observers) return;
        foreach (EventHandler<ManagementSnapshot> observer in observers.GetInvocationList())
            try { observer(this, value); } catch (Exception) { /* Observers cannot undo committed obligations. */ }
    }
    private static RecoveryDocument CopyDocument(RecoveryDocument before, IEnumerable<RecoveryEntry> entries) => new(1, before.SessionId, before.WorkspaceId, before.CreatedUtc, before.OriginalCamera, entries.ToArray());
    private void ReleaseIdentitySafely(NativeWindowIdentity identity)
    {
        try { platform.ReleaseIdentity(identity); }
        catch (Exception) { /* A metadata-cleanup failure must not skip other identities or undo a durable acknowledgement. */ }
    }
    private static bool TryPlacement(Guid id, Guid workspace, CapturedWindow captured, CameraState camera, out WindowPlacement? placement)
    {
        var seed = new WindowPlacement(id, workspace,
            new(Path.GetFileNameWithoutExtension(captured.Identity.ExecutablePath), captured.Identity.ExecutablePath, captured.Identity.ClassName),
            new(new(0, 0), new(captured.ScreenBounds.Width, captured.ScreenBounds.Height)), captured.State);
        return TryRebase(seed, captured, camera, out placement);
    }
    private static bool TryRebase(WindowPlacement placement, CapturedWindow captured, CameraState camera, out WindowPlacement? rebased)
    {
        var rect = captured.ScreenBounds;
        // Reuse phase 4's guarded screen->world conversion and physical-edge roundtrip.
        // An unchecked screen+camera sum can lose pixels long before double overflows.
        var temporary = placement.Move(new(new(0, 0), new(rect.Width, rect.Height))).WithState(captured.State)
            .Pin(new(new(rect.Left, rect.Top)));
        return WindowPinningGeometry.TryUnpin(temporary, camera, out rebased);
    }
    private static bool Bounded(PixelRect rect) => rect.IsUsable && rect.Left >= -30000 && rect.Top >= -30000 && rect.Right <= 30000 && rect.Bottom <= 30000;
    private static PixelRect? Parking(PixelRect actual, DesktopTopology topology)
    {
        if (topology.Monitors.Count == 0 || actual.Width > 60000 || actual.Height > 60000) return null;
        var width = (int)actual.Width; var height = (int)actual.Height;
        var envelopeRight = topology.Monitors.Max(m => m.Bounds.Right); var envelopeLeft = topology.Monitors.Min(m => m.Bounds.Left);
        var envelopeBottom = topology.Monitors.Max(m => m.Bounds.Bottom); var envelopeTop = topology.Monitors.Min(m => m.Bounds.Top);
        var candidates = new (double X, double Y)[] { (envelopeRight + 1, envelopeTop), (envelopeLeft - width - 1, envelopeTop), (envelopeLeft, envelopeBottom + 1), (envelopeLeft, envelopeTop - height - 1), (-30000, -30000), (30000 - width, -30000), (-30000, 30000 - height), (30000 - width, 30000 - height) };
        foreach (var (x, y) in candidates)
        {
            if (x < -30000 || y < -30000 || x + width > 30000 || y + height > 30000) continue;
            var rect = new PixelRect((int)x, (int)y, (int)x + width, (int)y + height);
            if (!topology.Monitors.Any(m => x < m.Bounds.Right && x + width > m.Bounds.Left && y < m.Bounds.Bottom && y + height > m.Bounds.Top)) return rect;
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        RequestRecovery();
        if (lifecycleSource is not null)
        {
            lifecycleSource.Invalidated -= OnLifecycleInvalidated;
            try { await lifecycleSource.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { /* Event teardown must never prevent original-window recovery below. */ }
        }
        try { if (initialized && (!startup || startupConfirmed) && !unreadable) await RestoreAsync(false, CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            await mutation.WaitAsync().ConfigureAwait(false);
            try { observations.Clear(); monitorPins.Clear(); suspendedPins.Clear(); visiblePending.Clear(); monitorRecapture.Clear(); closed = true; store.Changed -= OnChanged; lock (queueGate) { pending = null; lifecyclePending = false; } Publish(ManagementState.Closed, Snapshot.Results); await journal.DisposeAsync().ConfigureAwait(false); }
            finally { mutation.Release(); }
            await DrainAsync().ConfigureAwait(false);
        }
    }
}
