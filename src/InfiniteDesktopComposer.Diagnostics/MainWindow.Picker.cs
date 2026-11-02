using System.Windows;
using InfiniteDesktopComposer.Application.Management;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private WindowPickerWindow? _pickerWindow;

    private async Task OpenDesktopEditorAsync()
    {
        if (_closed) return;
        if (_overviewWindow is { IsVisible: true, IsDesktopNavigation: true }) CancelDesktopZoom();
        if (_overviewWindow is { IsVisible: true }) { _overviewWindow.Activate(); return; }
        if (_management is null || _sessions is null)
            throw new InvalidOperationException("Редактор недоступен. Проверьте хранилище и восстановление в диагностике.");
        var opened = await _management.BeginOverviewAsync(_lifetime.Token);
        if (_closed) return;
        if (!opened.Applied) throw new InvalidOperationException(opened.Message ?? "Редактор сейчас недоступен.");
        ShowOverview(opened);
    }

    private async Task PickDesktopWindowsAsync()
    {
        if (_closed || _management is null || _sessions is null) return;
        if (_overviewWindow?.HasDraftChanges == true)
            throw new InvalidOperationException("Сначала примените или отмените черновик.");
        CloseOverview();
        var picker = new WindowPickerWindow(_catalog, DesktopDiagnosticOptions(), _options.SmokeTest);
        _pickerWindow = picker;
        bool? accepted;
        try { accepted = picker.ShowDialog(); }
        finally { _pickerWindow = null; }
        if (_closed) return;
        if (accepted == true)
        {
            var results = await _sessions.ManageNewAsync(picker.Selections, cancellationToken: _lifetime.Token);
            ShowManagementResults(results);
            if (results.Any(result => result.Outcome != MotionOutcome.Applied))
                DesktopFeedback("Часть окон не добавлена. " + string.Join(" · ", results.Where(result => result.Outcome != MotionOutcome.Applied).Select(result => result.Message ?? result.Outcome.ToString())));
        }
        await OpenDesktopEditorAsync();
    }

    private async Task ChangeDesktopPinAsync(WindowPinRequest request)
    {
        if (_closed || _management is null || _overviewWindow?.HasDraftChanges == true) return;
        CloseOverview();
        var result = await _management.SetPinnedAsync(request.WindowId, request.Pinned, _lifetime.Token);
        if (result.Outcome != MotionOutcome.Applied) DesktopFeedback(result.Message ?? result.Outcome.ToString());
        if (!_closed) await OpenDesktopEditorAsync();
    }

    private async Task NavigateDesktopWindowAsync(Guid windowId)
    {
        if (_closed || _management is null || _overviewWindow?.HasDraftChanges == true) return;
        CloseOverview();
        var result = await _management.NavigateToAsync(windowId, _lifetime.Token);
        if (result.Outcome != MotionOutcome.Applied) DesktopFeedback(result.Message ?? result.Outcome.ToString());
        else _hud?.ShowStatus("Переход к окну");
    }
}
