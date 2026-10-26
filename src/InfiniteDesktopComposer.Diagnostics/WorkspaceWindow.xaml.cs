using System.Windows;
using InfiniteDesktopComposer.Application.Sessions;

namespace InfiniteDesktopComposer.Diagnostics;

// Compatibility host for the phase 9 smoke and optional standalone diagnostics.
public partial class WorkspaceWindow : Window
{
    private readonly WorkspacePanel panel;
    internal WorkspaceWindow(WorkspaceCoordinator sessions, bool redactTitles = false)
    {
        InitializeComponent();
        panel = new(sessions, redactTitles);
        PanelHost.Content = panel;
    }
    internal int SavedWindowCount => panel.SavedWindowCount;
    internal int RuntimeCandidateCount => panel.RuntimeCandidateCount;
    internal bool LaunchPermissionChecked => panel.LaunchPermissionChecked;
    internal Guid? SelectedSavedWindowId => panel.SelectedSavedWindowId;
    internal Task RefreshViewAsync() => panel.RefreshViewAsync();
    internal void SelectSavedWindow(Guid id) => panel.SelectSavedWindow(id);
    internal Task SaveSelectedWindowAsync() => panel.SaveSelectedWindowAsync();
    internal Task RefreshRuntimeCandidatesAsync() => panel.RefreshRuntimeCandidatesAsync();
    internal static string[] ParseArguments(string value, bool singleEmpty) => WorkspacePanel.ParseArguments(value, singleEmpty);
    private void OnWorkspaceClosed(object? sender, EventArgs args) => panel.Dispose();
}
