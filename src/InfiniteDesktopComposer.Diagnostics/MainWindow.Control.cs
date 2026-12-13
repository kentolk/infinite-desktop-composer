using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Input;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private readonly ComposerStateStore _store = new(new WorkspaceSession(
        new WorkspaceIdentity(Guid.NewGuid(), "Рабочее"),
        new CameraState(new VirtualPoint(0, 0), 1), Array.Empty<WindowPlacement>()));
    private ComposerController _controller = null!;
    private ComposerCommandPump _pump = null!;
    private IComposerCommandSink _commandSink = null!;
    private IGlobalInputSource _input = null!;
    private SnapshotRenderQueue _renderQueue = null!;
    private readonly SemaphoreSlim _inputLifecycle = new(1, 1);
    private HwndSource? _hostSource;
    private long _lastRenderedVersion = -1;
    private bool _cleanupComplete;
    private bool _inputBusy;
    private ControlSmokeEvidence? _controlSmoke;

    private void InitializeControl()
    {
        _controller = new ComposerController(_store, ResolveMonitorKey);
        _pump = new ComposerCommandPump(_controller, enableAutomaticInertia: !_options.SmokeTest);
        _commandSink = new RecoveryCommandSink(_pump, () => { _sessions?.CancelRestore(); _management?.RequestRecovery(); }, SignalManagedRecovery);
        _input = new WindowsGlobalInputSource(_commandSink, TryQueueDesktopWheel);
        _renderQueue = new SnapshotRenderQueue(
            action => { _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, action); }, RenderSnapshot);
        _store.Changed += OnComposerChanged;
        HotkeyLetter.ItemsSource = Enumerable.Range('A', 26).Select(value => ((char)value).ToString()).ToArray();
        HotkeyLetter.SelectedItem = "R";
        RenderSnapshot(_store.Snapshot);
        SetInputControls();
        SourceInitialized += (_, _) =>
        {
            _hostSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _hostSource?.AddHook(HostWindowProcedure);
        };
    }

    private nint HostWindowProcedure(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Cancellation is an atomic signal only; no capture is taken from another process.
        if (!_closed && message is 0x001F or 0x0215 // WM_CANCELMODE / WM_CAPTURECHANGED
            && _controller.Snapshot.Mode is ComposerMode.Panning or ComposerMode.Inertia or ComposerMode.Overview)
            _pump.RequestCancel(InputCancelReason.CaptureLost);
        return 0;
    }

    private void OnComposerChanged(object? sender, ComposerSnapshot snapshot)
    {
        // Never run view code in the controller/native producer call stack.
        ObserveDesktopZoomState(snapshot);
        _renderQueue.Publish(snapshot);
        if (snapshot.Mode == ComposerMode.Recovery && _controller.Snapshot.Mode == ComposerMode.Recovery && _management is not null
            && _sessions?.HandlesRecoveryInternally != true && Volatile.Read(ref _recoveryScheduled) == 0 && Volatile.Read(ref _directRecovery) == 0)
            QueueManagedRecovery();
    }

    private void RenderSnapshot(ComposerSnapshot snapshot)
    {
        if (_closed || snapshot.Version <= _lastRenderedVersion)
            return;
        _lastRenderedVersion = snapshot.Version;
        var camera = snapshot.Session.Camera.Fallback;
        ControlStateText.Text = string.Create(CultureInfo.InvariantCulture,
            $"Режим: {snapshot.Mode} · Камера: {camera.Position.X:0.##}, {camera.Position.Y:0.##} · Масштаб: {camera.Zoom:0.##} · Отмена: {snapshot.LastCancellation?.ToString() ?? "—"}");
        RenderGeometry(camera);
        _phantoms?.Reposition();
        CompleteRecoveryButton.IsEnabled = false; // Only the engine acknowledges durable recovery.
        SetManagementControls();
        UpdateDesktopHud(snapshot);
    }

    private void SetInputControls()
    {
        var editable = !_closed && !_inputBusy && !_input.IsRunning && !_options.SmokeTest;
        StartInputButton.IsEnabled = editable;
        StopInputButton.IsEnabled = !_closed && !_inputBusy && _input.IsRunning && !_options.SmokeTest;
        HotkeyControl.IsEnabled = HotkeyAlt.IsEnabled = HotkeyShift.IsEnabled = HotkeyLetter.IsEnabled = editable;
        CancelInputButton.IsEnabled = RecoveryButton.IsEnabled = !_closed && !_options.SmokeTest;
    }

    private async void OnStartInputClick(object sender, RoutedEventArgs e)
    {
        if (_closed || _inputBusy) return;
        _inputBusy = true;
        SetInputControls();
        try
        {
            var modifiers = InputModifiers.None;
            if (HotkeyControl.IsChecked == true) modifiers |= InputModifiers.Control;
            if (HotkeyAlt.IsChecked == true) modifiers |= InputModifiers.Alt;
            if (HotkeyShift.IsChecked == true) modifiers |= InputModifiers.Shift;
            var letter = (string?)HotkeyLetter.SelectedItem ?? "R";
            var hotkey = new EmergencyHotkey(modifiers, letter[0]);
            await _inputLifecycle.WaitAsync(_lifetime.Token);
            try
            {
                if (_closed) return;
                var result = await _input.StartAsync(new GlobalInputOptions(hotkey), _lifetime.Token);
                if (!_closed)
                    InputStatusText.Text = result.Started ? $"Ввод включён · {modifiers} + {letter}"
                        : $"Ввод не включён · код ОС: {result.NativeError?.ToString() ?? "—"} · {result.Message ?? "ошибка регистрации"}";
                if (result.Started && _sessions is not null)
                {
                    try { await _sessions.SaveSettingsAsync(new(hotkey, _sessions.Settings.LaunchPolicy, _sessions.Settings.AutoRestoreLastActive, _sessions.Settings.Desktop), _lifetime.Token); }
                    catch (Exception exception) { if (!_closed) ManagementResultsText.Text = "Настройка действует, но не сохранена: " + exception.Message; }
                }
            }
            finally { _inputLifecycle.Release(); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (ArgumentException)
        {
            if (!_closed) InputStatusText.Text = "Для аварийной клавиши требуется Ctrl или Alt и буква A–Z.";
        }
        catch (Exception exception)
        {
            if (!_closed) InputStatusText.Text = $"Ошибка запуска ввода: {exception.GetType().Name}";
        }
        finally { _inputBusy = false; SetInputControls(); }
    }

    private async void OnStopInputClick(object sender, RoutedEventArgs e)
    {
        if (_closed || _inputBusy) return;
        _inputBusy = true;
        SetInputControls();
        try
        {
            await _inputLifecycle.WaitAsync();
            try
            {
                await _input.StopAsync();
                if (!_closed) InputStatusText.Text = "Ввод выключен";
            }
            finally { _inputLifecycle.Release(); }
        }
        catch (Exception exception)
        {
            if (!_closed) InputStatusText.Text = $"Ошибка остановки ввода: {exception.GetType().Name}";
        }
        finally { _inputBusy = false; SetInputControls(); }
    }

    private void RecordCleanupFailure(Exception exception)
    {
        _managementCleanupFailed = true;
        ManagementStatusText.Text = "Завершение не подтверждено: " + exception.Message;
        if (_options.SmokeTest) ((App)System.Windows.Application.Current).MarkSmokeFailed();
    }

    private void OnCancelInputClick(object sender, RoutedEventArgs e) => _pump.RequestCancel(InputCancelReason.User);
    private void OnRecoveryClick(object sender, RoutedEventArgs e) => _commandSink.RequestRecovery();
    private void OnCompleteRecoveryClick(object sender, RoutedEventArgs e)
    {
        QueueManagedRecovery();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_options.SmokeTest && !_exitRequested && _tray is not null)
        {
            e.Cancel = true; Hide(); StopCandidateRefresh(); return;
        }
        if (_cleanupComplete) return;
        e.Cancel = true;
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _pump.RequestCancel(InputCancelReason.Shutdown);
        CloseOverview();
        _settingsWindow?.Close();
        _pickerWindow?.Close();
        SetInputControls();
        CompleteRecoveryButton.IsEnabled = RefreshButton.IsEnabled = false;
        _store.Changed -= OnComposerChanged;
        _renderQueue.Stop();
        _hostSource?.RemoveHook(HostWindowProcedure);
        // An Exit click may arrive while initial scan/SQLite loading is awaiting I/O.
        // Keep its resources owned until the startup task has observed cancellation.
        if (_hostStartupTask is { } startupTask)
        {
            try { await startupTask; }
            catch (Exception) { /* The startup path already reports its own failure. */ }
        }
        await FinishDesktopZoomAsync();
        // Await rather than block the dispatcher: StartAsync/StopAsync may still be completing.
        await _inputLifecycle.WaitAsync();
        try
        {
            try { await _input.StopAsync(); }
            finally { await _input.DisposeAsync(); }
        }
        catch (Exception exception)
        {
            // Preserve a failed smoke exit if cleanup could not be verified.
            InputStatusText.Text = $"Ошибка завершения ввода: {exception.GetType().Name}";
            if (_options.SmokeTest) ((App)System.Windows.Application.Current).MarkSmokeFailed();
        }
        finally
        {
            _inputLifecycle.Release();
            // Cleanup must complete even if one stage fails: each stage records its own failure.
            try { await CloseSessionsAsync(); }
            catch (Exception exception) { RecordCleanupFailure(exception); }
            try { await CloseManagementAsync(); }
            catch (Exception exception) { RecordCleanupFailure(exception); }
            try { await CloseSessionStorageAsync(); }
            catch (Exception exception) { RecordCleanupFailure(exception); }
            try { await _pump.DisposeAsync(); }
            catch (Exception)
            {
                if (_options.SmokeTest) ((App)System.Windows.Application.Current).MarkSmokeFailed();
            }
            _controller.Dispose();
            DisposeDesktopShell();
            _cleanupComplete = true;
            // Stop/Dispose may complete synchronously. Re-enter Close only after this
            // Closing event has returned and WPF has applied e.Cancel.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Close));
        }
    }

    private async Task RunControlSmokeAsync()
    {
        var observations = new List<ControlObservation>();
        var passed = false;
        string? error = null;
        try
        {
            if (_input.IsRunning) throw new InvalidOperationException("Smoke must not install input hooks.");
            var gesture = Guid.NewGuid();
            await ObserveCommandAsync(new BeginPan(gesture, new ScreenPoint(100, 200)),
                snapshot => snapshot.Mode == ComposerMode.Panning, "begin", observations);
            await ObserveCommandAsync(new MovePan(gesture, new ScreenPoint(120, 230)),
                snapshot => snapshot.Session.Camera.Fallback.Position == new VirtualPoint(-20, -30), "move", observations);
            await ObserveCommandAsync(new EndPan(gesture, new ScreenPoint(150, 260)),
                snapshot => snapshot.Mode == ComposerMode.Normal && snapshot.Session.Camera.Fallback.Position == new VirtualPoint(-50, -60), "end-final-absolute", observations);
            await ObserveCommandAsync(new EnterOverview(), snapshot => snapshot.Mode == ComposerMode.Overview && snapshot.Draft is not null,
                "overview", observations);
            await ObserveSignalAsync(() => _pump.RequestCancel(InputCancelReason.User),
                snapshot => snapshot.Mode == ComposerMode.Normal && snapshot.Draft is null && snapshot.LastCancellation == InputCancelReason.User,
                "cancel-overview", observations);
            await ObserveCommandAsync(new BeginInertia(Guid.NewGuid()), snapshot => snapshot.Mode == ComposerMode.Inertia,
                "inertia-boundary", observations);
            var cancelledOperation = _controller.OperationToken;
            await ObserveSignalAsync(_pump.RequestRecovery,
                snapshot => snapshot.Mode == ComposerMode.Recovery && snapshot.OperationId is null, "recovery", observations);
            var tokenCancelled = cancelledOperation.IsCancellationRequested;
            await ObserveCommandAsync(new CompleteRecovery(), snapshot => snapshot.Mode == ComposerMode.Normal,
                "complete-state-only-recovery", observations);
            var coalescing = await RunRenderCoalescingSmokeAsync();
            passed = tokenCancelled && coalescing.Passed && !_input.IsRunning && _store.Snapshot.Session.Camera.Fallback.Position == new VirtualPoint(-50, -60);
            _controlSmoke = new ControlSmokeEvidence(passed, tokenCancelled, _input.IsRunning, observations, null, coalescing);
        }
        catch (Exception exception) { error = exception.GetType().Name; }
        _controlSmoke ??= new ControlSmokeEvidence(passed, false, _input.IsRunning, observations, error);
        if (!_closed) InputStatusText.Text = _controlSmoke.Passed ? "Control smoke: PASS · ввод выключен" : $"Control smoke: FAIL · {error ?? "проверка состояния"}";
    }

    private Task ObserveCommandAsync(ComposerCommand command, Func<ComposerSnapshot, bool> expected,
        string step, List<ControlObservation>? observations) => ObserveSignalAsync(() =>
        {
            if (!_pump.TryPost(command)) throw new InvalidOperationException("Command was rejected by pump.");
        }, expected, step, observations);

    private async Task ObserveSignalAsync(Action post, Func<ComposerSnapshot, bool> expected,
        string step, List<ControlObservation>? observations)
    {
        var previousVersion = _store.Snapshot.Version;
        var completion = new TaskCompletionSource<ComposerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object? sender, ComposerSnapshot snapshot)
        {
            if (snapshot.Version > previousVersion && expected(snapshot)) completion.TrySetResult(snapshot);
        }
        _store.Changed += Observe;
        try
        {
            post();
            var snapshot = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5), _lifetime.Token);
            observations?.Add(new ControlObservation(step, snapshot.Version, snapshot.Mode.ToString(),
                snapshot.Session.Camera.Fallback.Position.X, snapshot.Session.Camera.Fallback.Position.Y, snapshot.Session.Camera.Fallback.Zoom,
                snapshot.LastCancellation?.ToString(), snapshot.Draft is not null));
        }
        finally { _store.Changed -= Observe; }
    }

    private async Task<RenderCoalescingEvidence> RunRenderCoalescingSmokeAsync()
    {
        // Use the production handoff with a deliberately delayed UI scheduler.
        // The snapshots still come from real commands processed by the shared pump.
        const int moves = 512;
        var pendingUiActions = new ConcurrentQueue<Action>();
        var scheduled = 0;
        var maximumPending = 0;
        var rendered = 0;
        ComposerSnapshot? lastRendered = null;
        ComposerSnapshot? publishDuringDrain = null;
        SnapshotRenderQueue delayed = null!;
        delayed = new SnapshotRenderQueue(action =>
        {
            pendingUiActions.Enqueue(action);
            Interlocked.Increment(ref scheduled);
            maximumPending = Math.Max(maximumPending, pendingUiActions.Count);
        }, snapshot =>
        {
            lastRendered = snapshot;
            rendered++;
            if (publishDuringDrain is { } next)
            {
                publishDuringDrain = null;
                delayed.Publish(next);
            }
        });
        void Observe(object? sender, ComposerSnapshot snapshot) => delayed.Publish(snapshot);
        var gesture = Guid.NewGuid();
        _store.Changed += Observe;
        try
        {
            await ObserveCommandAsync(new BeginPan(gesture, new ScreenPoint(0, 0)),
                snapshot => snapshot.Mode == ComposerMode.Panning, "stress-begin", null);
            for (var index = 1; index <= moves; index++)
            {
                var expected = new VirtualPoint(-50 - index, -60 - index * 2);
                await ObserveCommandAsync(new MovePan(gesture, new ScreenPoint(index, index * 2)),
                    snapshot => snapshot.Session.Camera.Fallback.Position == expected, "stress-move", null);
            }
        }
        finally { _store.Changed -= Observe; }
        var delayedVersion = _store.Snapshot.Version;
        var boundedBeforeDrain = scheduled == 1 && pendingUiActions.Count == 1 && rendered == 0;
        await ObserveCommandAsync(new EndPan(gesture, new ScreenPoint(0, 0)),
            snapshot => snapshot.Mode == ComposerMode.Normal && snapshot.Session.Camera.Fallback.Position == new VirtualPoint(-50, -60),
            "stress-end", null);
        var latest = _store.Snapshot;
        publishDuringDrain = latest;
        if (pendingUiActions.TryDequeue(out var first)) first();
        var renderedDelayedLatest = lastRendered?.Version == delayedVersion;
        var rescheduledAfterPublication = scheduled == 2 && pendingUiActions.Count == 1;
        if (pendingUiActions.TryDequeue(out var second)) second();
        var passed = boundedBeforeDrain && renderedDelayedLatest && rescheduledAfterPublication && maximumPending == 1
            && pendingUiActions.IsEmpty && rendered == 2 && lastRendered?.Version == latest.Version;
        delayed.Stop();
        return new RenderCoalescingEvidence(passed, moves + 2, maximumPending, scheduled, rendered,
            delayedVersion, latest.Version, lastRendered?.Version ?? -1, rescheduledAfterPublication);
    }
}

internal sealed record ControlObservation(string Step, long Version, string Mode, double CameraX, double CameraY,
    double Zoom, string? LastCancellation, bool HasDraft);
internal sealed record ControlSmokeEvidence(bool Passed, bool RecoveryCancelledOperation, bool InputRunning,
    IReadOnlyList<ControlObservation> Observations, string? ErrorType, RenderCoalescingEvidence? RenderCoalescing = null);
internal sealed record RenderCoalescingEvidence(bool Passed, int StateUpdates, int MaximumPendingUiActions,
    int ScheduledUiActions, int RenderedSnapshots, long LatestDelayedVersion, long LatestStateVersion,
    long RenderedVersion, bool RescheduledPublicationDuringDrain);
