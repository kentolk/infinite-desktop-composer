using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Sessions;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class WorkspaceWindow : Window
{
    private readonly WorkspaceCoordinator sessions;
    private readonly bool redactTitles;
    private readonly CancellationTokenSource refreshLifetime = new();
    private int refreshScheduled, refreshPending;
    private bool closed, busy, rendering, loadingProfile, profileDirty, argumentsDirty, settingsDirty;
    private Guid? editingWindowId;
    private string[] loadedArguments = [];
    private string message = "";

    internal WorkspaceWindow(WorkspaceCoordinator sessions, bool redactTitles = false)
    {
        this.sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        this.redactTitles = redactTitles;
        InitializeComponent();
        sessions.Changed += OnSessionsChanged;
        SetControls();
    }

    internal int SavedWindowCount => SavedWindowsGrid.Items.Count;
    internal int RuntimeCandidateCount => RuntimeCandidatesCombo.Items.Count;
    internal bool LaunchPermissionChecked => ProfileEnabledCheckBox.IsChecked == true;
    internal Guid? SelectedSavedWindowId => (SavedWindowsGrid.SelectedItem as SavedWindowRow)?.Placement.Id;

    private void OnWorkspaceLoaded(object sender, RoutedEventArgs e) => QueueRefresh();
    private void OnSessionsChanged(object? sender, EventArgs args) => QueueRefresh();

    private void QueueRefresh()
    {
        if (closed) return;
        Interlocked.Exchange(ref refreshPending, 1);
        if (Interlocked.Exchange(ref refreshScheduled, 1) != 0) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(async () =>
        {
            try
            {
                while (!closed && Interlocked.Exchange(ref refreshPending, 0) != 0)
                    await RefreshViewAsync();
            }
            finally
            {
                Interlocked.Exchange(ref refreshScheduled, 0);
                if (!closed && Volatile.Read(ref refreshPending) != 0) QueueRefresh();
            }
        }));
    }

    internal async Task RefreshViewAsync()
    {
        try
        {
            var workspaces = await sessions.ListWorkspacesAsync(refreshLifetime.Token);
            var layouts = await sessions.ListLayoutsAsync(refreshLifetime.Token);
            if (closed) return;
            var active = sessions.ActiveDefinition;
            var workspaceId = (WorkspacesCombo.SelectedItem as WorkspaceIdentity)?.Id ?? active?.Session.Workspace.Id;
            var layoutId = (LayoutsCombo.SelectedItem as SavedLayout)?.Id;
            var savedId = SelectedSavedWindowId;
            rendering = true;
            try
            {
                WorkspacesCombo.ItemsSource = workspaces;
                WorkspacesCombo.SelectedItem = workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId);
                LayoutsCombo.ItemsSource = layouts;
                LayoutsCombo.SelectedItem = layouts.FirstOrDefault(layout => layout.Id == layoutId);
                var lastRestore = sessions.LastRestoreResult;
                var outcomes = active is not null && lastRestore?.Workspace.Id == active.Session.Workspace.Id
                    ? lastRestore.Windows.ToDictionary(result => result.WindowId) : [];
                var suspended = active?.MonitorPins.Where(pin => pin.Suspended).Select(pin => pin.WindowId).ToHashSet() ?? [];
                var rows = active?.Session.Windows.Select(window => new SavedWindowRow(window,
                    $"{window.MatchRule.ProcessName} · {window.Id.ToString()[..8]}",
                    suspended.Contains(window.Id) ? "Ожидает монитор" : (window.PinState is not null ? "Закреплено · " : "") + StateText(window.State),
                    outcomes.TryGetValue(window.Id, out var result) ? StatusText(result.Status) : "Сохранено",
                    outcomes.TryGetValue(window.Id, out var detail) ? detail.Detail : null)).ToArray() ?? [];
                SavedWindowsGrid.ItemsSource = rows;
                SavedWindowsGrid.SelectedItem = rows.FirstOrDefault(row => row.Placement.Id == savedId);
                ActiveWorkspaceText.Text = active is null ? "Нет активного пространства" : active.Session.Workspace.Name;
                var restored = outcomes.Values.Count(result => result.Status == RestoreWindowStatus.Restored);
                var ambiguous = outcomes.Values.Count(result => result.Status == RestoreWindowStatus.Ambiguous);
                RestoreSummaryText.Text = sessions.IsRestoring ? "Восстановление выполняется… Остальные окна могут получить отдельный результат."
                    : $"Сохранённых окон: {rows.Length} · Восстановлено: {restored} · Неоднозначных: {ambiguous}";
                if (!settingsDirty) AutoRestoreCheckBox.IsChecked = sessions.Settings.AutoRestoreLastActive;
                LaunchPolicyText.Text = $"Запуск: максимум {sessions.Settings.LaunchPolicy.MaxAttempts} попыток · ожидание окна {sessions.Settings.LaunchPolicy.WindowWaitTimeout.TotalSeconds:0.#} с. Отмена не завершает запущенные приложения.";
            }
            finally { rendering = false; }
            LoadSelectedProfile();
            RenderStatus(); SetControls();
        }
        catch (OperationCanceledException) when (refreshLifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!closed) { message = error.Message; RenderStatus(); SetControls(); } }
    }

    internal void SelectSavedWindow(Guid id)
        => SavedWindowsGrid.SelectedItem = SavedWindowsGrid.Items.Cast<SavedWindowRow>().FirstOrDefault(row => row.Placement.Id == id);

    private void LoadSelectedProfile(bool force = false)
    {
        var window = (SavedWindowsGrid.SelectedItem as SavedWindowRow)?.Placement;
        if (!force && window?.Id == editingWindowId && profileDirty) return;
        loadingProfile = true;
        try
        {
            editingWindowId = window?.Id;
            loadedArguments = window?.LaunchProfile?.Arguments.ToArray() ?? [];
            TitlePatternText.Text = window?.MatchRule.TitlePattern ?? "";
            WindowClassText.Text = window?.MatchRule.WindowClass ?? "";
            MatchProcessText.Text = window?.MatchRule.ProcessName ?? "";
            MatchExecutableText.Text = window?.MatchRule.ExecutablePath ?? "";
            MatchIdentityText.Text = window?.MatchRule.AdditionalIdentity ?? "";
            MatchPriorityText.Text = (window?.MatchRule.Priority ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            WindowAutoLaunchCheckBox.IsChecked = window?.AutoLaunch == true;
            ProfileExecutableText.Text = window?.LaunchProfile?.ExecutablePath ?? "";
            ProfileWorkingDirectoryText.Text = window?.LaunchProfile?.WorkingDirectory ?? "";
            ProfileArgumentsText.Text = string.Join(Environment.NewLine, loadedArguments);
            SingleEmptyArgumentCheckBox.IsChecked = loadedArguments.Length == 1 && loadedArguments[0].Length == 0;
            ProfileEnabledCheckBox.IsChecked = window?.LaunchProfile?.IsEnabled == true;
            SelectedWindowText.Text = window is null ? "Выберите сохранённое окно слева."
                : $"{window.MatchRule.ProcessName} · класс: {window.MatchRule.WindowClass ?? "—"} · {window.Id.ToString()[..8]}";
            profileDirty = false; argumentsDirty = false;
        }
        finally { loadingProfile = false; }
    }

    private void OnSavedWindowSelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (!rendering) { LoadSelectedProfile(); RenderStatus(); SetControls(); } }
    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e) { if (!rendering) SetControls(); }
    private void OnToolbarTextChanged(object sender, TextChangedEventArgs e) => SetControls();
    private void OnProfileTextChanged(object sender, TextChangedEventArgs e)
    { if (!loadingProfile) { profileDirty = true; SetControls(); } }
    private void OnArgumentsTextChanged(object sender, TextChangedEventArgs e)
    { if (!loadingProfile) { profileDirty = true; argumentsDirty = true; SetControls(); } }
    private void OnProfilePermissionChanged(object sender, RoutedEventArgs e)
    { if (!loadingProfile) { profileDirty = true; SetControls(); } }
    private void OnArgumentsPermissionChanged(object sender, RoutedEventArgs e)
    { if (!loadingProfile) { profileDirty = true; argumentsDirty = true; SetControls(); } }
    private void OnAutoRestoreChanged(object sender, RoutedEventArgs e) { if (!rendering) settingsDirty = true; }

    private void SetControls()
    {
        if (SavedWindowsGrid is null || ProfilePanel is null) return;
        var available = !closed && !busy && !sessions.IsRestoring;
        WorkspacesCombo.IsEnabled = LayoutsCombo.IsEnabled = SavedWindowsGrid.IsEnabled = available;
        NewWorkspaceNameText.IsEnabled = NewLayoutNameText.IsEnabled = available;
        CreateWorkspaceButton.IsEnabled = available && !string.IsNullOrWhiteSpace(NewWorkspaceNameText.Text);
        RestoreWorkspaceButton.IsEnabled = available && WorkspacesCombo.SelectedItem is WorkspaceIdentity;
        SaveCurrentButton.IsEnabled = available && sessions.ActiveDefinition is not null;
        SaveLayoutButton.IsEnabled = available && sessions.ActiveDefinition is not null && !string.IsNullOrWhiteSpace(NewLayoutNameText.Text);
        RestoreLayoutButton.IsEnabled = available && LayoutsCombo.SelectedItem is SavedLayout;
        AutoRestoreCheckBox.IsEnabled = SaveSettingsButton.IsEnabled = available;
        RefreshCandidatesButton.IsEnabled = available;
        RuntimeCandidatesCombo.IsEnabled = available;
        ResolveWindowButton.IsEnabled = available && SelectedSavedWindowId is not null && RuntimeCandidatesCombo.SelectedItem is RuntimeRow;
        ProfilePanel.IsEnabled = available && SelectedSavedWindowId is not null;
        SaveWindowButton.IsEnabled = available && SelectedSavedWindowId is not null;
        CancelRestoreButton.IsEnabled = !closed && sessions.IsRestoring;
    }

    private void RenderStatus()
    {
        var selected = SavedWindowsGrid.SelectedItem as SavedWindowRow;
        SessionStatusText.Text = string.Join(" · ", new[] { sessions.LastError, message, selected?.Detail }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (closed || busy || sessions.IsRestoring) return;
        busy = true; SetControls();
        try { await operation(); }
        catch (OperationCanceledException) { if (!closed) message = "Операция отменена. Проверьте отдельные результаты окон."; }
        catch (Exception error) { if (!closed) message = error.Message; }
        finally { busy = false; if (!closed) { QueueRefresh(); RenderStatus(); SetControls(); } }
    }

    private async void OnCreateWorkspaceClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    {
        var created = await sessions.CreateWorkspaceAsync(NewWorkspaceNameText.Text);
        if (!closed) { NewWorkspaceNameText.Clear(); message = $"Создано пространство «{created.Name}»."; }
    });
    private async void OnRestoreWorkspaceClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    {
        if (WorkspacesCombo.SelectedItem is not WorkspaceIdentity selected) return;
        message = "Восстановление пространства…"; RenderStatus();
        var result = await sessions.RestoreWorkspaceAsync(selected);
        if (!closed) message = RestoreText(result);
    });
    private async void OnSaveCurrentClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    { await sessions.SaveCurrentAsync(); if (!closed) message = "Текущая раскладка сохранена."; });
    private async void OnSaveLayoutClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    {
        var saved = await sessions.SaveLayoutAsync(NewLayoutNameText.Text);
        if (!closed) { NewLayoutNameText.Clear(); message = $"Сохранён снимок «{saved.Name}»."; }
    });
    private async void OnRestoreLayoutClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    {
        if (LayoutsCombo.SelectedItem is not SavedLayout selected) return;
        message = "Восстановление сохранённой раскладки…"; RenderStatus();
        var result = await sessions.RestoreLayoutAsync(selected.Id);
        if (!closed) message = RestoreText(result);
    });
    private async void OnSaveSettingsClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    {
        var settings = sessions.Settings;
        await sessions.SaveSettingsAsync(new(settings.Hotkey, settings.LaunchPolicy, AutoRestoreCheckBox.IsChecked == true));
        if (!closed) { settingsDirty = false; message = "Настройка восстановления при запуске сохранена."; }
    });

    internal async Task SaveSelectedWindowAsync()
    {
        var id = SelectedSavedWindowId ?? throw new InvalidOperationException("Выберите сохранённое окно.");
        var current = sessions.ActiveDefinition?.Session.Windows.SingleOrDefault(window => window.Id == id)
            ?? throw new InvalidOperationException("Сохранённая запись больше не доступна.");
        if (!int.TryParse(MatchPriorityText.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var priority))
            throw new ArgumentException("Приоритет должен быть целым числом.");
        var rule = new WindowMatchRule(MatchProcessText.Text, Optional(MatchExecutableText.Text), Optional(WindowClassText.Text),
            Optional(TitlePatternText.Text), priority, Optional(MatchIdentityText.Text));
        var path = Optional(ProfileExecutableText.Text);
        LaunchProfile? profile = null;
        if (path is not null)
        {
            var args = argumentsDirty ? ParseArguments(ProfileArgumentsText.Text, SingleEmptyArgumentCheckBox.IsChecked == true) : loadedArguments;
            profile = new(current.LaunchProfile?.Id ?? Guid.NewGuid(), path, args, Optional(ProfileWorkingDirectoryText.Text), ProfileEnabledCheckBox.IsChecked == true);
        }
        else if (ProfileEnabledCheckBox.IsChecked == true) throw new ArgumentException("Для разрешения запуска укажите полный путь к .exe.");
        await sessions.ConfigureWindowAsync(id, rule, WindowAutoLaunchCheckBox.IsChecked == true, profile);
        if (!closed) { profileDirty = false; argumentsDirty = false; message = "Параметры окна сохранены. Разрешение запуска: " + (profile?.IsEnabled == true ? "включено." : "выключено."); }
    }
    private async void OnSaveWindowClick(object sender, RoutedEventArgs e) => await RunOperationAsync(SaveSelectedWindowAsync);

    internal async Task RefreshRuntimeCandidatesAsync()
    {
        var runtime = await sessions.GetRuntimeWindowsAsync();
        if (closed) return;
        RuntimeCandidatesCombo.ItemsSource = runtime.Select((window, index) => new RuntimeRow(window,
            redactTitles ? $"Тестовое окно {index + 1} · {window.ProcessName}" : $"{window.ProcessName} · PID {window.ProcessId} · {window.Title} · {window.WindowClass ?? "—"}")).ToArray();
        RuntimeCandidatesCombo.SelectedItem = null;
        message = $"Доступно наблюдений: {runtime.Count}. Для сопоставления выберите точное окно.";
        SetControls();
    }
    private async void OnRefreshCandidatesClick(object sender, RoutedEventArgs e) => await RunOperationAsync(RefreshRuntimeCandidatesAsync);
    private async void OnResolveWindowClick(object sender, RoutedEventArgs e) => await RunOperationAsync(async () =>
    {
        if (SelectedSavedWindowId is not { } savedId || RuntimeCandidatesCombo.SelectedItem is not RuntimeRow runtime) return;
        var result = await sessions.ResolveWindowAsync(savedId, runtime.Window.RuntimeId);
        if (!closed) message = StatusText(result.Status) + (result.Detail is null ? "" : ": " + result.Detail);
    });
    private void OnCancelRestoreClick(object sender, RoutedEventArgs e)
    { sessions.CancelRestore(); message = "Запрошена отмена восстановления."; QueueRefresh(); RenderStatus(); }

    private void OnWorkspaceClosed(object? sender, EventArgs e)
    {
        if (closed) return;
        closed = true; refreshLifetime.Cancel(); sessions.Changed -= OnSessionsChanged;
        // Closing this modeless view does not cancel a restore; Cancel and host Recovery are explicit.
    }
    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    internal static string[] ParseArguments(string value, bool singleEmpty)
        => value.Length == 0 ? singleEmpty ? [""] : [] : value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    private static string RestoreText(WorkspaceRestoreResult result)
    {
        var restored = result.Windows.Count(window => window.Status == RestoreWindowStatus.Restored);
        return $"Восстановлено {restored} из {result.Windows.Count} окон. Остальные результаты показаны в списке.";
    }
    private static string StateText(SavedWindowState state) => state switch
    { SavedWindowState.Minimized => "Свёрнуто", SavedWindowState.Maximized => "Развёрнуто", _ => "Обычное" };
    private static string StatusText(RestoreWindowStatus status) => status switch
    {
        RestoreWindowStatus.Restored => "Восстановлено", RestoreWindowStatus.NotFound => "Не найдено",
        RestoreWindowStatus.Ambiguous => "Несколько совпадений", RestoreWindowStatus.LaunchDenied => "Запуск не разрешён",
        RestoreWindowStatus.LaunchFailed => "Ошибка запуска", RestoreWindowStatus.TimedOut => "Истекло ожидание",
        RestoreWindowStatus.AccessDenied => "Нет доступа", _ => "Не восстановлено"
    };
    private sealed record SavedWindowRow(WindowPlacement Placement, string Label, string State, string Status, string? Detail);
    private sealed record RuntimeRow(RuntimeWindow Window, string Label);
}
