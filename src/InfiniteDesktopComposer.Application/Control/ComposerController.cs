using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Application.Motion;

namespace InfiniteDesktopComposer.Application.Control;

/// <summary>Serializes state commits. Cancellation callbacks and observers run only after the commit lock is released.</summary>
public sealed class ComposerController : IDisposable
{
    private readonly ComposerStateStore store;
    private readonly object gate = new();
    private const int RetainedOperationIdCount = 256;
    private readonly Queue<Guid> operationIdHistory = new();
    private readonly HashSet<Guid> usedOperationIds = [];
    private CancellationTokenSource? operation;
    private ScreenPoint? panPointer;
    private CameraState? panCamera;
    private string? panMonitorKey;
    private readonly PanVelocityTracker velocityTracker = new();
    private InertiaMotion? inertia;
    private InertiaSettings inertiaSettings = InertiaSettings.Default;
    private CameraState? inertiaCamera;
    private string? inertiaMonitorKey;
    private bool overviewApplying;
    private bool disposed;
    private readonly Func<ScreenPoint, string?>? monitorResolver;

    public ComposerController(ComposerStateStore store, Func<ScreenPoint, string?>? monitorResolver = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        this.monitorResolver = monitorResolver;
    }

    public ComposerSnapshot Snapshot => store.Snapshot;
    public InertiaSettings AppliedInertiaSettings { get { lock (gate) return inertiaSettings; } }
    public bool IsInertiaRunning { get { lock (gate) return !disposed && Snapshot.Mode == ComposerMode.Inertia && inertia is { IsActive: true }; } }
    public CancellationToken OperationToken
    {
        get { lock (gate) return operation?.Token ?? new CancellationToken(true); }
    }

    public ComposerCommandResult Dispatch(ComposerCommand command) => DispatchCore(command, false, null);

    // The pump already owns its priority generation. Ordinary queued entries additionally
    // carry the controller's external-input epoch, checked inside the mutation lock.
    internal ComposerCommandResult DispatchQueued(ComposerCommand command, long? expectedQueueEpoch = null)
        => DispatchCore(command, true, expectedQueueEpoch);

    private ComposerCommandResult DispatchCore(ComposerCommand command, bool fromPump, long? expectedQueueEpoch)
    {
        ArgumentNullException.ThrowIfNull(command);
        CancellationTokenSource? cancelled = null;
        ComposerSnapshot? published = null;
        ComposerCommandResult result;
        lock (gate)
        {
            var before = Snapshot;
            if (disposed) return Reject("Controller is disposed.", before);
            if (expectedQueueEpoch is { } expected && expected != before.InputQueueEpoch)
                return Reject("Queued input predates an external operation boundary.", before);
            var session = before.Session;
            var draft = before.Draft;
            var id = before.OperationId;
            var cancellation = before.LastCancellation;
            var replaceOperation = false;
            Guid? newOperation = null;
            InertiaMotion? newInertia = null;
            CameraState? newInertiaCamera = null;
            string? newInertiaMonitorKey = null;
            switch (command)
            {
                case UpdateInertiaSettings update:
                    if (update.Settings is null || before.Mode is ComposerMode.Overview or ComposerMode.Recovery)
                        return Reject("Motion settings are blocked in the current mode.", before);
                    inertiaSettings = update.Settings;
                    session = session.WithMode(ComposerMode.Normal);
                    replaceOperation = true;
                    cancellation = InputCancelReason.NewOperation;
                    break;
                case ReplaceManagedWindows replace:
                    if (before.Version != replace.ExpectedVersion || session.Workspace.Id != replace.WorkspaceId || before.Mode is ComposerMode.Overview or ComposerMode.Recovery)
                        return Reject("Stale or blocked management replacement.", before);
                    try { session = new(session.Workspace, session.Camera, replace.Windows, session.Mode); }
                    catch (ArgumentException) { return Reject("Invalid managed windows.", before); }
                    break;
                case FinishManagedRecovery finish:
                    if (before.Version != finish.ExpectedVersion || session.Workspace.Id != finish.WorkspaceId || before.Mode != ComposerMode.Recovery || finish.OriginalCamera is null)
                        return Reject("Stale or inactive managed recovery.", before);
                    session = new(session.Workspace, finish.OriginalCamera, [], ComposerMode.Normal);
                    draft = null;
                    replaceOperation = true;
                    break;
                case BeginPan begin:
                    if (before.Mode is ComposerMode.Overview or ComposerMode.Recovery)
                        return Reject("Pan is blocked in the current mode.", before);
                    if (!Fresh(begin.GestureId) || begin.Pointer is null)
                        return Reject("Pan requires a fresh identity and pointer.", before);
                    panPointer = begin.Pointer;
                    // A gesture belongs to the monitor under its initial pointer; later moves cannot steal it.
                    panMonitorKey = monitorResolver?.Invoke(begin.Pointer);
                    panCamera = panMonitorKey is null ? session.Camera.Fallback : session.Camera[panMonitorKey];
                    velocityTracker.Reset();
                    if (begin.TimestampMilliseconds is { } beginTime) velocityTracker.Record(begin.Pointer, beginTime);
                    session = session.WithMode(ComposerMode.Panning);
                    newOperation = begin.GestureId;
                    replaceOperation = true;
                    if (id is not null) cancellation = InputCancelReason.NewOperation;
                    break;
                case MovePan move:
                    if (!MatchesPan(before, move.GestureId) || move.Pointer is null)
                        return Reject("Stale pan movement.", before);
                    if (!TryPanCamera(move.Pointer, out var moveCamera))
                        return Reject("Pan produced a nonfinite position.", before);
                    // The gesture belongs to the monitor resolved at BeginPan; other monitors keep their cameras.
                    session = session.WithMonitorCamera(panMonitorKey, moveCamera!);
                    if (move.TimestampMilliseconds is { } moveTime) velocityTracker.Record(move.Pointer, moveTime);
                    else velocityTracker.Reset();
                    break;
                case EndPan end:
                    if (!MatchesPan(before, end.GestureId) || end.Pointer is null)
                        return Reject("Stale pan end.", before);
                    if (!TryPanCamera(end.Pointer, out var endCamera))
                        return Reject("Pan produced a nonfinite position.", before);
                    session = session.WithMonitorCamera(panMonitorKey, endCamera!).WithMode(ComposerMode.Normal);
                    if (inertiaSettings.Enabled && end.TimestampMilliseconds is { } endTime && velocityTracker.TryRelease(end.Pointer, endTime, out var velocity))
                    {
                        var candidate = new InertiaMotion(velocity!, endTime, inertiaSettings);
                        if (candidate.IsActive)
                        {
                            newInertia = candidate;
                            newInertiaCamera = endCamera;
                            newInertiaMonitorKey = panMonitorKey;
                            session = session.WithMode(ComposerMode.Inertia);
                            newOperation = Guid.NewGuid();
                        }
                    }
                    replaceOperation = true;
                    break;
                case TickInertia tick:
                    if (before.Mode != ComposerMode.Inertia || id != tick.OperationId || inertia is null || inertiaCamera is null ||
                        !inertia.TryAdvance(tick.TimestampMilliseconds, out var frame)) return Reject("Stale or invalid inertia tick.", before);
                    // Inertia offsets are screen pixels; the 1:1 projection maps them straight to world space.
                    var inertiaX = inertiaCamera.Position.X - frame!.OffsetX;
                    var inertiaY = inertiaCamera.Position.Y - frame.OffsetY;
                    if (!double.IsFinite(inertiaX) || !double.IsFinite(inertiaY))
                    {
                        session = session.WithMode(ComposerMode.Normal); replaceOperation = true;
                        break;
                    }
                    session = session.WithMonitorCamera(inertiaMonitorKey, new(new(inertiaX, inertiaY), inertiaCamera.Zoom));
                    if (frame.Stopped) { session = session.WithMode(ComposerMode.Normal); replaceOperation = true; }
                    break;
                case NavigateCamera navigate:
                    if (before.Version != navigate.ExpectedVersion || session.Workspace.Id != navigate.WorkspaceId ||
                        before.Mode is ComposerMode.Overview or ComposerMode.Recovery || navigate.TargetCamera is null ||
                        !session.Windows.Any(w => w.Id == navigate.WindowId && w.PinState is null && w.State == SavedWindowState.Normal))
                        return Reject("Stale or unavailable navigation target.", before);
                    session = session.WithMonitorCamera(navigate.MonitorKey, navigate.TargetCamera).WithMode(ComposerMode.Normal);
                    replaceOperation = true;
                    cancellation = InputCancelReason.NewOperation;
                    break;
                case NavigateCanvasCamera navigate:
                    if (before.Version != navigate.ExpectedVersion || session.Workspace.Id != navigate.WorkspaceId ||
                        before.Mode != ComposerMode.Normal || navigate.TargetCamera is null || navigate.TargetCamera.Zoom != 1)
                        return Reject("Stale or unavailable canvas navigation target.", before);
                    // Whole-desktop navigation: every monitor adopts the accepted 1:1 camera.
                    session = session.WithCamera(session.Camera.WithAllMonitors(navigate.TargetCamera));
                    replaceOperation = true;
                    cancellation = InputCancelReason.NewOperation;
                    break;
                case ZoomMonitorCamera zoom:
                    if (before.Mode is ComposerMode.Overview or ComposerMode.Recovery)
                        return Reject("Zoom is blocked in the current mode.", before);
                    if (zoom.Pointer is null || zoom.Delta == 0)
                        return Reject("Zoom requires a pointer and a non-zero delta.", before);
                    var zoomMonitorKey = monitorResolver?.Invoke(zoom.Pointer);
                    var zoomSource = zoomMonitorKey is null ? session.Camera.Fallback : session.Camera[zoomMonitorKey];
                    if (!Overview.DesktopOverviewGeometry.TryWheel(zoomSource, zoom.Pointer, zoom.Delta, out var zoomedCamera))
                        return Reject("Zoom produced a nonrepresentable camera.", before);
                    session = session.WithMonitorCamera(zoomMonitorKey, zoomedCamera!);
                    break;
                case BeginInertia begin:
                    if (before.Mode is ComposerMode.Overview or ComposerMode.Recovery)
                        return Reject("Inertia is blocked in the current mode.", before);
                    if (!Fresh(begin.OperationId)) return Reject("Inertia requires a fresh identity.", before);
                    session = session.WithMode(ComposerMode.Inertia);
                    newOperation = begin.OperationId;
                    replaceOperation = true;
                    if (id is not null) cancellation = InputCancelReason.NewOperation;
                    break;
                case EndInertia end:
                    if (before.Mode != ComposerMode.Inertia || id != end.OperationId)
                        return Reject("Stale inertia end.", before);
                    session = session.WithMode(ComposerMode.Normal);
                    replaceOperation = true;
                    break;
                case EnterOverview enter:
                    if (before.Mode is ComposerMode.Recovery or ComposerMode.Overview)
                        return Reject("Overview is blocked in the current mode.", before);
                    if (enter.ExpectedVersion is { } overviewVersion && overviewVersion != before.Version ||
                        enter.ExpectedInputRevision is { } overviewRevision && overviewRevision != before.InputRevision)
                        return Reject("Overview entry was superseded by newer state or input.", before);
                    draft = new OverviewDraft(session.WithMode(ComposerMode.Normal));
                    session = session.WithMode(ComposerMode.Overview);
                    newOperation = draft.Id;
                    overviewApplying = false;
                    replaceOperation = true;
                    if (id is not null) cancellation = InputCancelReason.NewOperation;
                    break;
                case EditOverviewBounds edit:
                    if (before.Mode != ComposerMode.Overview || draft?.Id != edit.DraftId || overviewApplying || edit.Bounds is null ||
                        edit.Bounds.Size.Width < 64 || edit.Bounds.Size.Height < 48 ||
                        !draft.Layout.Windows.Any(w => w.Id == edit.WindowId && w.PinState is null && w.State == SavedWindowState.Normal))
                        return Reject("Stale or read-only Overview card.", before);
                    draft = draft.WithWindowBounds(edit.WindowId, edit.Bounds);
                    break;
                case BeginOverviewApply apply:
                    if (before.Mode != ComposerMode.Overview || draft?.Id != apply.DraftId || before.Version != apply.ExpectedVersion || overviewApplying)
                        return Reject("Stale or already applying Overview.", before);
                    overviewApplying = true;
                    break;
                case FinishOverviewApply finish:
                    if (before.Mode != ComposerMode.Overview || draft?.Id != finish.DraftId || !overviewApplying ||
                        finish.Windows.Count != session.Windows.Count || finish.Windows.Any(w => w is null ||
                            !session.Windows.Any(original => original.Id == w.Id && original.WorkspaceId == w.WorkspaceId &&
                                original.MatchRule == w.MatchRule && original.PinState == w.PinState && original.AutoLaunch == w.AutoLaunch && original.LaunchProfile == w.LaunchProfile)) ||
                        finish.Windows.Select(w => w.Id).Distinct().Count() != finish.Windows.Count)
                        return Reject("Stale or invalid Overview completion.", before);
                    session = new(session.Workspace, session.Camera, finish.Windows, ComposerMode.Normal);
                    draft = null;
                    replaceOperation = true;
                    break;
                case CancelInput cancel:
                    if (!Enum.IsDefined(cancel.Reason)) return Reject("Unknown cancellation reason.", before);
                    if (before.Mode == ComposerMode.Recovery) return new(true, null, before);
                    session = session.WithMode(ComposerMode.Normal);
                    draft = null;
                    replaceOperation = true;
                    cancellation = cancel.Reason;
                    break;
                case RequestRecovery:
                    if (before.Mode == ComposerMode.Recovery) return new(true, null, before);
                    session = session.WithMode(ComposerMode.Recovery);
                    draft = null;
                    replaceOperation = true;
                    break;
                case CompleteRecovery:
                    if (before.Mode != ComposerMode.Recovery) return Reject("Recovery is not active.", before);
                    session = session.WithMode(ComposerMode.Normal);
                    replaceOperation = true;
                    break;
                case SwitchWorkspace change:
                    if (before.Mode == ComposerMode.Recovery) return Reject("Recovery blocks workspace changes.", before);
                    if (change.Session is null) return Reject("A workspace session is required.", before);
                    session = change.Session.WithMode(ComposerMode.Normal);
                    draft = null;
                    replaceOperation = true;
                    cancellation = InputCancelReason.WorkspaceChanged;
                    break;
                default: return Reject("Unknown command.", before);
            }

            if (replaceOperation)
            {
                if (session.Mode != ComposerMode.Overview) overviewApplying = false;
                cancelled = operation;
                operation = newOperation is null ? null : new CancellationTokenSource();
                inertia = newInertia;
                inertiaCamera = newInertiaCamera;
                inertiaMonitorKey = newInertiaMonitorKey;
                id = newOperation;
                if (newOperation is { } created) RememberOperation(created);
                if (session.Mode != ComposerMode.Panning) { panPointer = null; panCamera = null; panMonitorKey = null; velocityTracker.Reset(); }
            }
            var invalidateExternalQueue = !fromPump && command is CancelInput or RequestRecovery or SwitchWorkspace or BeginPan or BeginInertia or EnterOverview or UpdateInertiaSettings or NavigateCanvasCamera;
            published = new(before.Version + 1, session, draft, id, cancellation,
                before.InputRevision + (replaceOperation ? 1 : 0), before.InputQueueEpoch + (invalidateExternalQueue ? 1 : 0));
            store.Commit(published);
            result = new(true, null, published);
        }
        CancelAndDispose(cancelled);
        store.Publish(published);
        return result;
    }

    private bool Fresh(Guid id) => id != Guid.Empty && !usedOperationIds.Contains(id);

    // Replay rejection only needs recent identities; an unbounded set would grow for the
    // lifetime of a long-running session. Evicting the oldest keeps the history bounded.
    private void RememberOperation(Guid id)
    {
        if (!usedOperationIds.Add(id)) return;
        operationIdHistory.Enqueue(id);
        while (operationIdHistory.Count > RetainedOperationIdCount) usedOperationIds.Remove(operationIdHistory.Dequeue());
    }
    private static bool MatchesPan(ComposerSnapshot state, Guid id) => state.Mode == ComposerMode.Panning && state.OperationId == id;
    private static ComposerCommandResult Reject(string reason, ComposerSnapshot snapshot) => new(false, reason, snapshot);

    private bool TryPanCamera(ScreenPoint pointer, out CameraState? camera)
    {
        // Phase-4 projection is 1:1 (world − camera); zoom never scales the main canvas.
        var x = panCamera!.Position.X - (pointer.X - panPointer!.X);
        var y = panCamera.Position.Y - (pointer.Y - panPointer.Y);
        camera = double.IsFinite(x) && double.IsFinite(y)
            ? new(new(x, y), panCamera.Zoom) : null;
        return camera is not null;
    }

    private static void CancelAndDispose(CancellationTokenSource? source)
    {
        if (source is null) return;
        try { source.Cancel(); }
        catch (AggregateException) { /* Cancellation callbacks cannot undo an already committed transition. */ }
        finally { source.Dispose(); }
    }

    public void Dispose()
    {
        CancellationTokenSource? cancelled;
        ComposerSnapshot? published;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            cancelled = operation;
            operation = null;
            panPointer = null;
            panCamera = null;
            panMonitorKey = null;
            inertia = null; inertiaCamera = null; inertiaMonitorKey = null; velocityTracker.Reset();
            var before = Snapshot;
            published = new(before.Version + 1,
                before.Session.WithMode(before.Mode == ComposerMode.Recovery ? ComposerMode.Recovery : ComposerMode.Normal),
                null, null, InputCancelReason.Shutdown, before.InputRevision + 1, before.InputQueueEpoch + 1);
            store.Commit(published);
        }
        CancelAndDispose(cancelled);
        store.Publish(published);
    }
}
