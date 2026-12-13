using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class OverviewControllerTests
{
    private static ComposerController Create(out WindowPlacement window)
    {
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), "Overview");
        window = new(Guid.NewGuid(), workspace.Id, new("fixture"), new(new(1000, 500), new(300, 200)));
        return new(new(new(workspace, new CameraState(new(0, 0), 1), [window])));
    }

    [Fact]
    public void RequiredMoveThenEscapePreservesSourceAndDraftIdentity()
    {
        using var controller = Create(out var window);
        controller.Dispatch(new EnterOverview());
        var initial = controller.Snapshot.Draft!;
        var moved = new VirtualRect(new(1500, 800), window.Bounds.Size);
        Assert.True(controller.Dispatch(new EditOverviewBounds(initial.Id, window.Id, moved)).Applied);
        Assert.Equal(initial.Id, controller.Snapshot.Draft!.Id);
        Assert.Equal(moved, controller.Snapshot.Draft.Layout.Windows[0].Bounds);
        Assert.Equal(window.Bounds, initial.Layout.Windows[0].Bounds);
        Assert.Equal(window.Bounds, controller.Snapshot.Session.Windows[0].Bounds);
        controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        Assert.Equal(window.Bounds, controller.Snapshot.Session.Windows[0].Bounds);
        Assert.Null(controller.Snapshot.Draft);
    }

    [Theory]
    [InlineData(true, SavedWindowState.Normal)]
    [InlineData(false, SavedWindowState.Minimized)]
    [InlineData(false, SavedWindowState.Maximized)]
    public void PinnedAndNonNormalCardsCannotBeEdited(bool pinned, SavedWindowState state)
    {
        using var controller = Create(out var window);
        var current = window.WithState(state);
        if (pinned) current = current.Pin(new(new(100, 100), "monitor"));
        controller.Dispatch(new ReplaceManagedWindows(0, window.WorkspaceId, [current]));
        controller.Dispatch(new EnterOverview());
        var before = controller.Snapshot;
        Assert.False(controller.Dispatch(new EditOverviewBounds(before.Draft!.Id, window.Id, new(new(10, 10), new(400, 300)))).Applied);
        Assert.Same(before, controller.Snapshot);
    }

    [Fact]
    public void ApplySealsEditsAndOnlyCurrentDraftCanFinish()
    {
        using var controller = Create(out var window);
        controller.Dispatch(new EnterOverview()); var draft = controller.Snapshot.Draft!;
        Assert.True(controller.Dispatch(new BeginOverviewApply(draft.Id, controller.Snapshot.Version)).Applied);
        Assert.False(controller.Dispatch(new EditOverviewBounds(draft.Id, window.Id, new(new(10, 10), new(400, 300)))).Applied);
        Assert.False(controller.Dispatch(new FinishOverviewApply(Guid.NewGuid(), [window])).Applied);
        Assert.True(controller.Dispatch(new FinishOverviewApply(draft.Id, [window])).Applied);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.Null(controller.Snapshot.Draft);
    }

    [Fact]
    public void CancelOrRecoveryDefeatsSealedCompletionAndOldEdits()
    {
        using var controller = Create(out var window);
        controller.Dispatch(new EnterOverview()); var old = controller.Snapshot.Draft!.Id;
        Assert.True(controller.Dispatch(new BeginOverviewApply(old, controller.Snapshot.Version)).Applied);
        var token = controller.OperationToken;
        controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        Assert.True(token.IsCancellationRequested);
        Assert.False(controller.Dispatch(new FinishOverviewApply(old, [window])).Applied);
        controller.Dispatch(new EnterOverview());
        Assert.NotEqual(old, controller.Snapshot.Draft!.Id);
        Assert.False(controller.Dispatch(new EditOverviewBounds(old, window.Id, window.Bounds)).Applied);
        controller.Dispatch(new RequestRecovery());
        Assert.False(controller.Dispatch(new FinishOverviewApply(old, [window])).Applied);
        Assert.Equal(ComposerMode.Recovery, controller.Snapshot.Mode);
    }

    [Fact]
    public void InvalidSizeStaleApplyAndUnsealedCompletionAreRejected()
    {
        using var controller = Create(out var window);
        controller.Dispatch(new EnterOverview()); var draft = controller.Snapshot.Draft!;
        Assert.False(controller.Dispatch(new EditOverviewBounds(draft.Id, window.Id, new(new(10, 10), new(63, 48)))).Applied);
        Assert.False(controller.Dispatch(new BeginOverviewApply(draft.Id, controller.Snapshot.Version - 1)).Applied);
        Assert.False(controller.Dispatch(new FinishOverviewApply(draft.Id, [window])).Applied);
    }

    [Fact]
    public void DelayedOverviewEntryCannotOverrideNewerCompletedInput()
    {
        using var controller = Create(out _);
        var requested = controller.Snapshot;
        var gesture = Guid.NewGuid();
        controller.Dispatch(new BeginPan(gesture, new(0, 0)));
        controller.Dispatch(new EndPan(gesture, new(50, 0)));
        Assert.False(controller.Dispatch(new EnterOverview(requested.Version, requested.InputRevision)).Applied);
        Assert.Equal(ComposerMode.Normal, controller.Snapshot.Mode);
        Assert.Equal(-50, controller.Snapshot.Session.Camera.Fallback.Position.X);
    }

    [Fact]
    public void EnterOverviewHasCancelableFreshOperationAndInvalidatesOldInputEpoch()
    {
        using var controller = Create(out _);
        var oldEpoch = controller.Snapshot.InputQueueEpoch;
        controller.Dispatch(new EnterOverview());
        Assert.False(controller.OperationToken.IsCancellationRequested);
        Assert.Equal(controller.Snapshot.Draft!.Id, controller.Snapshot.OperationId);
        Assert.True(controller.Snapshot.InputQueueEpoch > oldEpoch);
    }
}
