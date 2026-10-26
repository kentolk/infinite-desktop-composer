using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Sessions;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

/// <summary>Explicit preference save boundary, separate from startup application and WPF feedback.</summary>
internal static class DesktopSettingsCommit
{
    internal static async Task<string?> SaveAsync(WorkspaceCoordinator sessions, ComposerController controller,
        WorkspaceUserSettings settings, CancellationToken cancellationToken)
    {
        var inertiaChanged = controller.AppliedInertiaSettings != settings.Desktop.Inertia;
        if (inertiaChanged && controller.Snapshot.Mode is ComposerMode.Overview or ComposerMode.Recovery)
            throw new InvalidOperationException("Для изменения инерции завершите черновик редактора или восстановление.");
        await sessions.SaveSettingsAsync(settings, cancellationToken);
        if (!inertiaChanged) return null;
        var result = controller.Dispatch(new UpdateInertiaSettings(settings.Desktop.Inertia));
        return result.Applied ? null : result.RejectionReason ?? "Инерция не применена к текущей операции.";
    }

    internal static void ApplyAutostart(IAutostartService autostart, bool requested)
    {
        if (requested ? !autostart.IsEnabled : autostart.HasRegistration) autostart.SetEnabled(requested);
    }
}
