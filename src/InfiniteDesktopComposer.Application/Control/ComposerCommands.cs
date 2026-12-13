using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Control;

public enum InputCancelReason { User, ModifierReleased, AdditionalModifier, Escape, CaptureLost, InputDisabled, QueueOverflow, WorkspaceChanged, NewOperation, Shutdown }
public abstract record ComposerCommand;
public sealed record BeginPan(Guid GestureId, ScreenPoint Pointer, double? TimestampMilliseconds = null) : ComposerCommand;
public sealed record MovePan(Guid GestureId, ScreenPoint Pointer, double? TimestampMilliseconds = null) : ComposerCommand;
public sealed record EndPan(Guid GestureId, ScreenPoint Pointer, double? TimestampMilliseconds = null) : ComposerCommand;
public sealed record BeginInertia(Guid OperationId) : ComposerCommand;
public sealed record EndInertia(Guid OperationId) : ComposerCommand;
public sealed record TickInertia(Guid OperationId, double TimestampMilliseconds) : ComposerCommand;
public sealed record UpdateInertiaSettings(InertiaSettings Settings) : ComposerCommand;
public sealed record NavigateCamera(long ExpectedVersion, Guid WorkspaceId, Guid WindowId, CameraState TargetCamera, string? MonitorKey = null) : ComposerCommand;
public sealed record NavigateCanvasCamera(long ExpectedVersion, Guid WorkspaceId, CameraState TargetCamera) : ComposerCommand;
/// <summary>Wheel zoom for the monitor under the pointer; the controller resolves the monitor key.</summary>
public sealed record ZoomMonitorCamera(ScreenPoint Pointer, int Delta) : ComposerCommand;
public sealed record EnterOverview(long? ExpectedVersion = null, long? ExpectedInputRevision = null) : ComposerCommand;
public sealed record EditOverviewBounds(Guid DraftId, Guid WindowId, VirtualRect Bounds) : ComposerCommand;
public sealed record BeginOverviewApply(Guid DraftId, long ExpectedVersion) : ComposerCommand;
public sealed record FinishOverviewApply : ComposerCommand
{
    public FinishOverviewApply(Guid DraftId, IReadOnlyList<WindowPlacement> Windows)
    {
        ArgumentNullException.ThrowIfNull(Windows);
        this.DraftId = DraftId;
        this.Windows = Array.AsReadOnly(Windows.ToArray());
    }
    public Guid DraftId { get; }
    public IReadOnlyList<WindowPlacement> Windows { get; }
}
public sealed record CancelInput(InputCancelReason Reason) : ComposerCommand;
public sealed record RequestRecovery : ComposerCommand;
public sealed record CompleteRecovery : ComposerCommand;
public sealed record SwitchWorkspace(WorkspaceSession Session) : ComposerCommand;
public sealed record ReplaceManagedWindows : ComposerCommand
{
    public ReplaceManagedWindows(long ExpectedVersion, Guid WorkspaceId, IReadOnlyList<WindowPlacement> Windows)
    {
        ArgumentNullException.ThrowIfNull(Windows);
        this.ExpectedVersion = ExpectedVersion; this.WorkspaceId = WorkspaceId;
        this.Windows = Array.AsReadOnly(Windows.ToArray());
    }
    public long ExpectedVersion { get; }
    public Guid WorkspaceId { get; }
    public IReadOnlyList<WindowPlacement> Windows { get; }
}
public sealed record FinishManagedRecovery(long ExpectedVersion, Guid WorkspaceId, CameraState OriginalCamera) : ComposerCommand;

/// <summary>Immutable runtime state; Mode has one authority in Session.</summary>
public sealed record ComposerSnapshot(long Version, WorkspaceSession Session, OverviewDraft? Draft,
    Guid? OperationId, InputCancelReason? LastCancellation, long InputRevision = 0, long InputQueueEpoch = 0)
{
    public ComposerMode Mode => Session.Mode;
}

public sealed record ComposerCommandResult(bool Applied, string? RejectionReason, ComposerSnapshot Snapshot);

public interface IComposerCommandSink
{
    bool TryPost(ComposerCommand command);
    void RequestCancel(InputCancelReason reason);
    void RequestRecovery();
}
