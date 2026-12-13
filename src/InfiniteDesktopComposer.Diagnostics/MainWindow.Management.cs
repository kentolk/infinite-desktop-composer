using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private WindowManagementEngine? _management;
    private bool _managementBusy;
    private bool _managementCleanupFailed;
    private int _recoveryScheduled;
    private int _directRecovery;
    private WindowManagementEngine? _pendingRecoveryTarget;
    private int _recoverySignalScheduled;
    private int _managementRenderScheduled;
    private readonly object _managementRenderGate = new();
    private ManagementSnapshot? _pendingManagementSnapshot;
    private PhantomWindowController? _phantoms;

    private async Task InitializeManagementAsync(string? isolatedPath = null, bool useSqlite = false)
    {
        if (_options.SmokeTest && !_options.MovementSmoke && !_options.OverviewSmoke && !_options.SessionSmoke && !_options.DesktopSmoke) return;
        try
        {
            var path = isolatedPath ?? Path.Combine(_options.DataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InfiniteDesktopComposer"), "recovery-v1.json");
            IRecoveryJournal journal;
            if (!_options.SmokeTest || useSqlite)
            {
                _workspaceStorage = await Task.Run(() => new SqliteWorkspaceStore(Path.Combine(Path.GetDirectoryName(path)!, "workspaces-v1.db"), path));
                if (_closed) { await _workspaceStorage.DisposeAsync(); _workspaceStorage = null; return; }
                journal = _workspaceStorage.RecoveryJournal;
            }
            else journal = new AtomicFileRecoveryJournal(path);
            _motionPlatform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
            var phantomActivation = new WindowsPhantomActivation();
            _management = new WindowManagementEngine(_controller, _store,
                _motionPlatform, journal,
                _options.SmokeTest ? null : new WindowsWindowEventSource(),
                phantomActivation, phantomActivation);
            _management.Changed += OnManagementChanged;
            _phantoms?.Dispose();
            _phantoms = _options.SmokeTest ? null : new PhantomWindowController(_management.Phantoms,
                () => _store.Snapshot.Session.Camera.Fallback,
                p => _ = _management.ActivatePhantomAsync(p.Id),
                p => _management.DismissPhantom(p.Id));
            await _management.InitializeAsync();
            if (_workspaceStorage is not null) await InitializeSessionsAsync();
            if (!_closed) RenderManagement(_management.Snapshot);
        }
        catch (Exception exception)
        {
            if (!_closed) ManagementStatusText.Text = $"Управление недоступно: {exception.GetType().Name}: {exception.Message}";
        }
        SetManagementControls();
    }

    private void OnManagementChanged(object? sender, ManagementSnapshot snapshot)
    {
        lock (_managementRenderGate) _pendingManagementSnapshot = snapshot;
        if (Interlocked.Exchange(ref _managementRenderScheduled, 1) != 0) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            ManagementSnapshot? latest;
            lock (_managementRenderGate)
            {
                latest = _pendingManagementSnapshot;
                _pendingManagementSnapshot = null;
                Interlocked.Exchange(ref _managementRenderScheduled, 0);
            }
            // Read live engine state: asynchronous publications can arrive out of order.
            if (!_closed && latest is not null) RenderManagement(_management?.Snapshot ?? latest);
        }));
    }

    private void RenderManagement(ManagementSnapshot snapshot)
    {
        ManagementStatusText.Text = $"{snapshot.State} · Ожидают восстановления: {snapshot.PendingRecoveryCount} · {snapshot.Message}";
        var selectedId = (ManagedWindowsList.SelectedItem as ManagedRow)?.Id;
        var suspended = snapshot.SuspendedPins.Select(pin => pin.WindowId).ToHashSet();
        var rows = _store.Snapshot.Session.Windows
            .Where(window => snapshot.ManagedWindowIds.Contains(window.Id))
            .Select(window =>
            {
                var exeName = Path.GetFileName(window.MatchRule.ExecutablePath);
                if (string.IsNullOrEmpty(exeName)) exeName = window.MatchRule.ExecutablePath;
                return new ManagedRow(window.Id, $"{window.Id.ToString()[..8]} · {exeName} · "
                    + (suspended.Contains(window.Id) ? "свободно · ожидает монитор" : window.PinState is null ? "свободно" : "закреплено")
                    + $" · {ManagedWindowStateText(window.State)}");
            }).ToArray();
        ManagedWindowsList.ItemsSource = rows;
        ManagedWindowsList.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId) ?? rows.FirstOrDefault();
        ShowManagementResults(snapshot.Results);
        SetManagementControls();
    }

    private static string ManagedWindowStateText(SavedWindowState state) => state switch
    {
        SavedWindowState.Minimized => "свёрнуто",
        SavedWindowState.Maximized => "развёрнуто",
        _ => "обычное"
    };

    private void ShowManagementResults(IEnumerable<MotionResult> results) =>
        ManagementResultsText.Text = string.Join(" · ", results.Select(result => $"{result.WindowId.ToString()[..8]}: {result.Outcome} {result.Message}"));

    private void SetManagementControls()
    {
        if (ManageSelectedButton is null) return;
        var available = !_closed && !_managementBusy && _sessions?.IsRestoring != true && !_options.SmokeTest && _management?.Snapshot.State is ManagementState.Ready or ManagementState.Managing;
        var active = available && _controller.Snapshot.Mode == ComposerMode.Normal;
        ManageSelectedButton.IsEnabled = active;
        PinSelectedButton.IsEnabled = UnpinSelectedButton.IsEnabled = active && ManagedWindowsList.SelectedItem is ManagedRow;
        NavigateSelectedButton.IsEnabled = available && ManagedWindowsList.SelectedItem is ManagedRow
            && _controller.Snapshot.Mode is ComposerMode.Normal or ComposerMode.Inertia;
        OverviewButton.IsEnabled = available && _store.Snapshot.Session.Windows.Count > 0
            && _controller.Snapshot.Mode is ComposerMode.Normal or ComposerMode.Inertia;
        RestoreManagedButton.IsEnabled = !_closed && !_managementBusy && !_options.SmokeTest && RecoveryUiPolicy.CanRestore(_management?.Snapshot);
        WorkspacesButton.IsEnabled = !_closed && !_options.SmokeTest && _sessions is not null;
    }

    private async void OnManageSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_management is null || _managementBusy || _closed) return;
        var selections = WindowsGrid.SelectedItems.Cast<WindowRow>().Where(row => row.IsCandidate)
            .Select(row => row.Selection).Where(selection => selection is not null).Cast<WindowSelection>().ToArray();
        if (selections.Length == 0) { ManagementStatusText.Text = "Выберите строки подходящих окон (Ctrl для нескольких)."; return; }
        _managementBusy = true; SetManagementControls();
        IReadOnlyList<MotionResult>? results = null;
        try { results = _sessions is null ? await _management.ManageAsync(selections) : await _sessions.ManageNewAsync(selections, cancellationToken: _lifetime.Token); }
        catch (Exception exception) { if (!_closed) ManagementStatusText.Text = exception.Message; }
        finally { _managementBusy = false; if (!_closed) { RenderManagement(_management.Snapshot); if (results is not null) ShowManagementResults(results); } }
    }

    private async Task SetSelectedPinAsync(bool pinned)
    {
        if (_management is null || _managementBusy || _closed || ManagedWindowsList.SelectedItem is not ManagedRow row) return;
        _managementBusy = true; SetManagementControls();
        MotionResult? result = null;
        try { result = await _management.SetPinnedAsync(row.Id, pinned); }
        catch (Exception exception) { if (!_closed) ManagementStatusText.Text = exception.Message; }
        finally { _managementBusy = false; if (!_closed) { RenderManagement(_management.Snapshot); if (result is not null) ShowManagementResults([result]); } }
    }
    private async void OnPinSelectedClick(object sender, RoutedEventArgs e) => await SetSelectedPinAsync(true);
    private async void OnUnpinSelectedClick(object sender, RoutedEventArgs e) => await SetSelectedPinAsync(false);
    private void OnManagedSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => SetManagementControls();

    private async void OnNavigateSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_management is null || _managementBusy || _closed || ManagedWindowsList.SelectedItem is not ManagedRow row) return;
        _managementBusy = true; SetManagementControls();
        MotionResult? result = null;
        try { result = await _management.NavigateToAsync(row.Id, _lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { if (!_closed) ManagementStatusText.Text = exception.Message; }
        finally { _managementBusy = false; if (!_closed) { RenderManagement(_management.Snapshot); if (result is not null) ShowManagementResults([result]); } }
    }

    private async void OnRestoreManagedClick(object sender, RoutedEventArgs e)
    {
        if (_management is null || _closed || _managementBusy) return;
        var startup = _management.Snapshot.State == ManagementState.RecoveryRequired;
        if (startup && MessageBox.Show(this, $"В журнале {_management.Snapshot.PendingRecoveryCount} окон предыдущего запуска. Восстановить их исходные позиции?",
            "Восстановление после перезапуска", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _managementBusy = true; SetManagementControls();
        try
        {
            await RestoreManagedAndResumeAsync(startup);
        }
        catch (Exception exception) { if (!_closed) ManagementStatusText.Text = exception.Message; }
        finally { _managementBusy = false; if (!_closed) RenderManagement(_management.Snapshot); }
    }

    private async Task RestoreManagedAndResumeAsync(bool startup)
    {
        var target = _management ?? throw new InvalidOperationException("Window management is unavailable.");
        Interlocked.Increment(ref _directRecovery);
        try
        {
            // This UI action owns native recovery; enqueueing it through the hook sink
            // would schedule a second cleanup after the confirmed operation.
            _sessions?.CancelRestore(); target.RequestRecovery();
            _controller.Dispatch(new RequestRecovery());
            await target.RestoreAsync(startup);
        }
        finally { Interlocked.Decrement(ref _directRecovery); }
        if (startup && _startupSessionPending && ReferenceEquals(_management, target)) await ResumeStartupSessionAsync();
    }

    // Native callbacks only latch and post this coalesced signal. Dispatcher/native/journal
    // work begins on a worker, never in the low-level hook producer's call stack.
    private void SignalManagedRecovery()
    {
        if (Interlocked.Exchange(ref _recoverySignalScheduled, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { QueueManagedRecovery(); }
            finally { Interlocked.Exchange(ref _recoverySignalScheduled, 0); }
        });
    }

    private void QueueManagedRecovery()
    {
        if (_closed || _management is not { } target) return;
        Interlocked.Exchange(ref _pendingRecoveryTarget, target);
        ScheduleManagedRecovery();
    }

    private void ScheduleManagedRecovery()
    {
        if (_closed || Interlocked.Exchange(ref _recoveryScheduled, 1) != 0) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
        {
            try
            {
                while (!_closed && Interlocked.Exchange(ref _pendingRecoveryTarget, null) is { } target)
                    if (ReferenceEquals(_management, target)) await target.RestoreAsync();
            }
            catch (Exception exception) { if (!_closed) ManagementStatusText.Text = exception.Message; }
            finally
            {
                Interlocked.Exchange(ref _recoveryScheduled, 0);
                if (!_closed && Volatile.Read(ref _pendingRecoveryTarget) is not null) ScheduleManagedRecovery();
            }
        }));
    }

    private async Task CloseManagementAsync()
    {
        StopCandidateRefresh();
        _phantoms?.Dispose(); _phantoms = null;
        if (_management is null) return;
        _management.Changed -= OnManagementChanged;
        try { _management.RequestRecovery(); await _management.DisposeAsync(); }
        catch (Exception exception)
        {
            _managementCleanupFailed = true;
            ManagementStatusText.Text = $"Восстановление не подтверждено: {exception.Message}. Журнал сохранён.";
            if (_options.SmokeTest) ((App)System.Windows.Application.Current).MarkSmokeFailed();
        }
    }
}

internal sealed record ManagedRow(Guid Id, string Label);
