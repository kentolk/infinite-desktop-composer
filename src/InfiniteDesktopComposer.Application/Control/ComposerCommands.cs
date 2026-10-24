using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Control;

public enum InputCancelReason { User, ModifierReleased, AdditionalModifier, Escape, CaptureLost, InputDisabled, QueueOverflow, WorkspaceChanged, NewOperation, Shutdown }
public abstract record ComposerCommand;
public sealed record BeginPan(Guid GestureId, ScreenPoint Pointer) : ComposerCommand;
public sealed record MovePan(Guid GestureId, ScreenPoint Pointer) : ComposerCommand;
public sealed record EndPan(Guid GestureId, ScreenPoint Pointer) : ComposerCommand;
public sealed record BeginInertia(Guid OperationId) : ComposerCommand;
public sealed record EndInertia(Guid OperationId) : ComposerCommand;
public sealed record EnterOverview : ComposerCommand;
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
    Guid? OperationId, InputCancelReason? LastCancellation)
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
