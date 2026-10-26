using System.IO;
using System.Windows;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Application.Sessions;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;
using InfiniteDesktopComposer.Infrastructure.Windows.Restoration;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private SqliteWorkspaceStore? _workspaceStorage;
    private WorkspaceCoordinator? _sessions;
    private WindowsRuntimeWindowSource? _runtimeWindows;
    private WorkspaceWindow? _workspaceWindow;
    private int _sessionsRenderScheduled;
    private bool _startupSessionPending;

    private async Task InitializeSessionsAsync()
    {
        if (_workspaceStorage is null || _management is null) return;
        _runtimeWindows = new WindowsRuntimeWindowSource();
        var matcher = new WindowMatchingService();
        _sessions = new WorkspaceCoordinator(_workspaceStorage, _store, _controller, _management, _runtimeWindows,
            matcher, new WindowsApplicationLaunchService(_runtimeWindows, matcher),
            () => new Infrastructure.Windows.Management.WindowsWindowMotionPlatform(new(Environment.ProcessId)).ReadPlacementTopology());
        _sessions.Changed += OnSessionsChanged;
        await _sessions.InitializeAsync(_lifetime.Token);
        _motionPlatform?.UpdateUserExclusions(_sessions.Settings.Desktop.ExcludedProcessNames, _sessions.Settings.Desktop.ExcludedClassNames);
        var hotkey = _sessions.Settings.Hotkey;
        HotkeyControl.IsChecked = hotkey.Modifiers.HasFlag(InputModifiers.Control);
        HotkeyAlt.IsChecked = hotkey.Modifiers.HasFlag(InputModifiers.Alt);
        HotkeyShift.IsChecked = hotkey.Modifiers.HasFlag(InputModifiers.Shift);
        if (hotkey.VirtualKey is >= 'A' and <= 'Z') HotkeyLetter.SelectedItem = ((char)hotkey.VirtualKey).ToString();
        _startupSessionPending = _management.Snapshot.State is ManagementState.RecoveryRequired or ManagementState.JournalBlocked;
        if (!_startupSessionPending) await ResumeStartupSessionAsync();
        SetManagementControls();
    }

    private async Task ResumeStartupSessionAsync()
    {
        if (_closed || _sessions is null || _management?.Snapshot.State is not (ManagementState.Ready or ManagementState.Managing)) return;
        _startupSessionPending = false;
        await _sessions.RestoreLastActiveAsync(_lifetime.Token);
        ApplyDesktopPreferences(_sessions.Settings.Desktop);
    }

    private void OnSessionsChanged(object? sender, EventArgs e)
    {
        if (_closed || Interlocked.Exchange(ref _sessionsRenderScheduled, 1) != 0) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            Interlocked.Exchange(ref _sessionsRenderScheduled, 0);
            if (_closed || _sessions is null) return;
            if (_sessions.LastError is { } error) ManagementResultsText.Text = "Сохранение / восстановление: " + error;
            else if (_sessions.LastRestoreResult is { } result)
                ManagementResultsText.Text = string.Join(" · ", result.Windows.Select(window => $"{window.WindowId.ToString()[..8]}: {window.Status} {window.Detail}"));
            SetManagementControls();
        }));
    }

    private void OnWorkspacesClick(object sender, RoutedEventArgs e)
    {
        if (_sessions is null || _closed) return;
        if (_workspaceWindow is { IsVisible: true }) { _workspaceWindow.Activate(); return; }
        var window = new WorkspaceWindow(_sessions, _options.SmokeTest) { Owner = this };
        _workspaceWindow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_workspaceWindow, window)) _workspaceWindow = null; };
        window.Show();
    }

    private async Task CloseSessionsAsync()
    {
        _workspaceWindow?.Close();
        if (_sessions is null) return;
        _sessions.CancelRestore();
        _sessions.Changed -= OnSessionsChanged;
        try { await _sessions.DisposeAsync(); }
        catch (Exception error)
        {
            _managementCleanupFailed = true;
            ManagementStatusText.Text = "Не удалось сохранить пространство: " + error.Message;
            if (_options.SmokeTest) ((App)System.Windows.Application.Current).MarkSmokeFailed();
        }
        finally { _sessions = null; }
    }

    private async Task CloseSessionStorageAsync()
    {
        if (_runtimeWindows is not null) { await _runtimeWindows.DisposeAsync(); _runtimeWindows = null; }
        if (_workspaceStorage is not null) { await _workspaceStorage.DisposeAsync(); _workspaceStorage = null; }
    }
}
