using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private readonly DesktopWheelQueue _desktopWheelQueue = new();
    private Task _desktopWheelDrainTask = Task.CompletedTask;
    private Task _desktopNavigationTask = Task.CompletedTask;
    private int _desktopZoomOpening;
    private long _desktopZoomObservedRevision;

    // Called on the native input thread: only immutable state, one bounded batch and one UI post.
    private bool TryQueueDesktopWheel(DesktopWheelInput input)
    {
        if (_closed || !_input.IsRunning || _options.SmokeTest || _sessions?.IsSettingsReady != true || _startupSessionPending)
            return false;
        var snapshot = _controller.Snapshot;
        var opening = Volatile.Read(ref _desktopZoomOpening) != 0;
        if (snapshot.Mode is not (ComposerMode.Normal or ComposerMode.Inertia) && !(opening && snapshot.Mode == ComposerMode.Overview))
            return false;
        if (!opening && input.Delta >= 0 && !_desktopWheelQueue.HasScheduledDrain) return false;
        if (!_desktopWheelQueue.TryOffer(snapshot.Session.Workspace.Id, snapshot.InputRevision, input.Pointer, input.Delta, out var schedule))
            return false;
        if (schedule)
        {
            try { _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _desktopWheelDrainTask = DrainDesktopWheelAsync())); }
            catch (InvalidOperationException) { _desktopWheelQueue.Cancel(); _desktopWheelQueue.CompleteDrain(); return false; }
        }
        return true;
    }

    private async Task DrainDesktopWheelAsync()
    {
        while (true)
        {
            if (_desktopWheelQueue.Take() is { } request)
            {
                try
                {
                    if (!_closed && _input.IsRunning && _desktopWheelQueue.IsCurrent(request))
                    {
                        var live = _controller.Snapshot;
                        if (live.Session.Workspace.Id == request.WorkspaceId && live.InputRevision == request.InputRevision)
                        {
                            if (_overviewWindow is { IsDesktopNavigation: true } zoom) zoom.ApplyDesktopWheel(request.Pointer, request.Delta);
                            else if (live.Mode is ComposerMode.Normal or ComposerMode.Inertia && request.Delta < 0)
                                await OpenDesktopOverviewAsync(request.Pointer, request.Delta, request);
                        }
                    }
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
                catch (Exception error) { if (!_closed) DesktopFeedback("Обзор рабочего стола: " + error.Message); }
            }
            if (_closed) _desktopWheelQueue.Cancel();
            if (_desktopWheelQueue.CompleteDrain()) return;
        }
    }

    private void ObserveDesktopZoomState(ComposerSnapshot snapshot)
    {
        var previousRevision = Interlocked.Exchange(ref _desktopZoomObservedRevision, snapshot.InputRevision);
        if (snapshot.Mode == ComposerMode.Recovery || snapshot.InputRevision != previousRevision && snapshot.LastCancellation is
            InputCancelReason.Escape or InputCancelReason.InputDisabled or InputCancelReason.Shutdown or InputCancelReason.WorkspaceChanged)
            _desktopWheelQueue.Cancel();
    }

    private async Task OpenDesktopOverviewAsync(ScreenPoint pointer, int delta, DesktopWheelRequest? request = null)
    {
        if (_closed || _management is null || _sessions?.IsSettingsReady != true || _startupSessionPending || delta >= 0) return;
        if (_overviewWindow is { IsVisible: true } existing)
        { if (existing.IsDesktopNavigation) existing.ApplyDesktopWheel(pointer, delta); return; }
        Volatile.Write(ref _desktopZoomOpening, 1);
        try
        {
            await DesktopOverviewAdmission.OpenAsync(_controller, _desktopWheelQueue, request, pointer, delta,
                () => _management.BeginOverviewAsync(_lifetime.Token), ReadDesktopTopology, () => !_closed, presentation =>
                {
                    try
                    {
                        var window = ShowOverview(presentation.Opened,
                            desktop: new(presentation.Bounds, presentation.Camera, presentation.Pointer, presentation.Delta),
                            topology: presentation.Topology);
                        if (_controller.Snapshot.Draft?.Id != presentation.Opened.DraftId) window.Close();
                    }
                    catch
                    {
                        if (_controller.Snapshot.Draft?.Id == presentation.Opened.DraftId) _controller.Dispatch(new CancelInput(InputCancelReason.User));
                        _overviewWindow?.Close();
                        throw;
                    }
                });
        }
        finally { Volatile.Write(ref _desktopZoomOpening, 0); }
    }

    private void AcceptDesktopOverview(OverviewWindow window, CameraState camera)
    {
        if (_closed || !ReferenceEquals(_overviewWindow, window) || !window.IsDesktopNavigation || _management is null) return;
        var workspace = _controller.Snapshot.Session.Workspace.Id;
        CloseOverview();
        _desktopNavigationTask = RunDesktopActionAsync(async () =>
        {
            if (_closed || _management is null) return;
            var result = await _management.NavigateCanvasAsync(workspace, camera, _lifetime.Token);
            if (result.Outcome != MotionOutcome.Applied && !_closed) DesktopFeedback(result.Message ?? "Переход отменён более новым действием.");
        });
    }

    private void CancelDesktopZoom()
    {
        _desktopWheelQueue.Cancel();
        if (_overviewWindow?.IsDesktopNavigation == true) _overviewWindow.Close();
    }

    private async Task FinishDesktopZoomAsync()
    {
        _desktopWheelQueue.Cancel();
        try { await _desktopWheelDrainTask; await _desktopNavigationTask; }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
}
