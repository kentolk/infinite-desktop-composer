using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Control;

/// <summary>Serializes state commits. Cancellation callbacks and observers run only after the commit lock is released.</summary>
public sealed class ComposerController : IDisposable
{
    private readonly ComposerStateStore store;
    private readonly object gate = new();
    private readonly HashSet<Guid> usedOperationIds = [];
    private CancellationTokenSource? operation;
    private ScreenPoint? panPointer;
    private CameraState? panCamera;
    private bool disposed;

    public ComposerController(ComposerStateStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
    }

    public ComposerSnapshot Snapshot => store.Snapshot;
    public CancellationToken OperationToken
    {
        get { lock (gate) return operation?.Token ?? new CancellationToken(true); }
    }

    public ComposerCommandResult Dispatch(ComposerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        CancellationTokenSource? cancelled = null;
        ComposerSnapshot? published = null;
        ComposerCommandResult result;
        lock (gate)
        {
            var before = Snapshot;
            if (disposed) return Reject("Controller is disposed.", before);
            var session = before.Session;
            var draft = before.Draft;
            var id = before.OperationId;
            var cancellation = before.LastCancellation;
            var replaceOperation = false;
            Guid? newOperation = null;
            switch (command)
            {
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
                    panCamera = session.Camera;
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
                    session = session.WithCamera(moveCamera!);
                    break;
                case EndPan end:
                    if (!MatchesPan(before, end.GestureId) || end.Pointer is null)
                        return Reject("Stale pan end.", before);
                    if (!TryPanCamera(end.Pointer, out var endCamera))
                        return Reject("Pan produced a nonfinite position.", before);
                    session = session.WithCamera(endCamera!).WithMode(ComposerMode.Normal);
                    replaceOperation = true;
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
                case EnterOverview:
                    if (before.Mode is ComposerMode.Recovery or ComposerMode.Overview)
                        return Reject("Overview is blocked in the current mode.", before);
                    draft = new OverviewDraft(session.WithMode(ComposerMode.Normal));
                    session = session.WithMode(ComposerMode.Overview);
                    replaceOperation = true;
                    if (id is not null) cancellation = InputCancelReason.NewOperation;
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
                cancelled = operation;
                operation = newOperation is null ? null : new CancellationTokenSource();
                id = newOperation;
                if (newOperation is { } created) usedOperationIds.Add(created);
                if (session.Mode != ComposerMode.Panning) { panPointer = null; panCamera = null; }
            }
            published = new(before.Version + 1, session, draft, id, cancellation);
            store.Commit(published);
            result = new(true, null, published);
        }
        CancelAndDispose(cancelled);
        store.Publish(published);
        return result;
    }

    private bool Fresh(Guid id) => id != Guid.Empty && !usedOperationIds.Contains(id);
    private static bool MatchesPan(ComposerSnapshot state, Guid id) => state.Mode == ComposerMode.Panning && state.OperationId == id;
    private static ComposerCommandResult Reject(string reason, ComposerSnapshot snapshot) => new(false, reason, snapshot);

    private bool TryPanCamera(ScreenPoint pointer, out CameraState? camera)
    {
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
            var before = Snapshot;
            published = new(before.Version + 1,
                before.Session.WithMode(before.Mode == ComposerMode.Recovery ? ComposerMode.Recovery : ComposerMode.Normal),
                null, null, InputCancelReason.Shutdown);
            store.Commit(published);
        }
        CancelAndDispose(cancelled);
        store.Publish(published);
    }
}
