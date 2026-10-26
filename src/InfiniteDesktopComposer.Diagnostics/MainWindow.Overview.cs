using System.Windows;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private OverviewWindow? _overviewWindow;

    private async void OnOverviewClick(object sender, RoutedEventArgs e)
    {
        if (_management is null || _closed || _managementBusy) return;
        if (_overviewWindow is { IsVisible: true }) { _overviewWindow.Activate(); return; }
        _managementBusy = true; SetManagementControls();
        try
        {
            var opened = await _management.BeginOverviewAsync(_lifetime.Token);
            if (_closed) return;
            if (!opened.Applied) { ManagementStatusText.Text = opened.Message ?? "Overview недоступен."; return; }
            ShowOverview(opened);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { if (!_closed) ManagementStatusText.Text = exception.Message; }
        finally { _managementBusy = false; if (!_closed) SetManagementControls(); }
    }

    private OverviewWindow ShowOverview(OverviewOpenResult opened, bool forceFallback = false)
    {
        var editor = new OverviewWindow(_controller, _store, _management!, opened, _options.SmokeTest, forceFallback, ReadDesktopTopology());
        if (IsVisible) editor.Owner = this;
        _overviewWindow = editor;
        editor.ManageWindowsRequested += (_, _) => { _ = RunDesktopActionAsync(PickDesktopWindowsAsync); };
        editor.SettingsRequested += (_, _) => OpenDesktopSettings();
        editor.PinChangeRequested += (_, request) => { _ = RunDesktopActionAsync(() => ChangeDesktopPinAsync(request)); };
        editor.NavigateWindowRequested += (_, id) => { _ = RunDesktopActionAsync(() => NavigateDesktopWindowAsync(id)); };
        editor.AppliedResults += (_, results) =>
        {
            if (_closed || _management is null) return;
            RenderManagement(_management.Snapshot);
            ShowManagementResults(results);
        };
        editor.Closed += (_, _) => { if (ReferenceEquals(_overviewWindow, editor)) _overviewWindow = null; if (!_closed) SetManagementControls(); };
        editor.Show();
        return editor;
    }

    private void CloseOverview() => _overviewWindow?.Close();
}
