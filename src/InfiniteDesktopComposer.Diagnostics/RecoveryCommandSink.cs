using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;

namespace InfiniteDesktopComposer.Diagnostics;

internal sealed class RecoveryCommandSink(IComposerCommandSink inner, Action latch, Action? queueRecovery = null) : IComposerCommandSink
{
    public bool TryPost(ComposerCommand command)
    {
        if (command is RequestRecovery) { RequestRecovery(); return true; }
        return inner.TryPost(command);
    }
    public void RequestCancel(InputCancelReason reason) => inner.RequestCancel(reason);
    public void RequestRecovery() { latch(); inner.RequestRecovery(); queueRecovery?.Invoke(); }
}

internal static class RecoveryUiPolicy
{
    internal static bool CanRestore(ManagementSnapshot? snapshot) => snapshot?.State is
        ManagementState.RecoveryRequired or ManagementState.Recovering or ManagementState.Managing
        || snapshot is { State: ManagementState.Ready, PendingRecoveryCount: > 0 }
        || snapshot is { State: ManagementState.JournalBlocked, PendingRecoveryCount: > 0 };
}
