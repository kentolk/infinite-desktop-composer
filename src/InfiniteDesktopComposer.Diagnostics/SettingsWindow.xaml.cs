using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Application.Sessions;

namespace InfiniteDesktopComposer.Diagnostics;

internal sealed record DesktopMonitorChoice(string? Id, string Name);

public partial class SettingsWindow : Window
{
    private readonly WorkspaceCoordinator? sessions;
    private readonly WorkspaceUserSettings initial;
    private readonly Func<WorkspaceUserSettings, Task<string?>> saveSettings;
    private readonly Func<bool, Task<string>> setInput;
    private readonly Action<HudPreferences> preview;
    private readonly Action showDiagnostics;
    private readonly WorkspacePanel? workspacePanel;
    private bool inputRunning, closed, busy;
    private sealed record HotkeyChoice(uint VirtualKey, string Name);

    internal SettingsWindow(WorkspaceCoordinator? sessions, WorkspaceUserSettings current,
        IReadOnlyList<DesktopMonitorChoice> monitors, bool inputRunning, bool autostartEnabled,
        Func<WorkspaceUserSettings, Task<string?>> saveSettings, Func<bool, Task<string>> setInput,
        Action<HudPreferences> preview, Action showDiagnostics, string diagnosticsSummary, bool redactTitles = false)
    {
        this.sessions = sessions;
        initial = current ?? throw new ArgumentNullException(nameof(current));
        this.saveSettings = saveSettings ?? throw new ArgumentNullException(nameof(saveSettings));
        this.setInput = setInput ?? throw new ArgumentNullException(nameof(setInput));
        this.preview = preview ?? throw new ArgumentNullException(nameof(preview));
        this.showDiagnostics = showDiagnostics ?? throw new ArgumentNullException(nameof(showDiagnostics));
        this.inputRunning = inputRunning;
        ArgumentNullException.ThrowIfNull(monitors);
        InitializeComponent();
        var desktop = current.Desktop;
        AutostartCheck.IsChecked = desktop.StartWithWindows;
        UpdateAutostartStatus(autostartEnabled);
        StartInputCheck.IsChecked = desktop.StartInputOnLaunch;
        InertiaEnabledCheck.IsChecked = desktop.Inertia.Enabled;
        RetentionText.Text = Format(desktop.Inertia.RetentionPerFrame);
        StopSpeedText.Text = Format(desktop.Inertia.StopSpeed);
        HudEnabledCheck.IsChecked = desktop.Hud.Enabled;
        HudVisibleText.Text = Format(desktop.Hud.VisibleFor.TotalSeconds);
        HudFadeText.Text = Format(desktop.Hud.FadeDuration.TotalMilliseconds);
        ExcludedProcessesText.Text = string.Join(Environment.NewLine, desktop.ExcludedProcessNames);
        ExcludedClassesText.Text = string.Join(Environment.NewLine, desktop.ExcludedClassNames);
        ControlModifierCheck.IsChecked = current.Hotkey.Modifiers.HasFlag(InputModifiers.Control);
        AltModifierCheck.IsChecked = current.Hotkey.Modifiers.HasFlag(InputModifiers.Alt);
        ShiftModifierCheck.IsChecked = current.Hotkey.Modifiers.HasFlag(InputModifiers.Shift);
        WindowsModifierCheck.IsChecked = current.Hotkey.Modifiers.HasFlag(InputModifiers.Windows);
        var keys = Enumerable.Range('A', 26).Select(key => new HotkeyChoice((uint)key, ((char)key).ToString())).ToList();
        if (keys.All(key => key.VirtualKey != current.Hotkey.VirtualKey))
            keys.Add(new(current.Hotkey.VirtualKey, $"VK 0x{current.Hotkey.VirtualKey:X2} (сохранено)"));
        HotkeyKeyCombo.ItemsSource = keys;
        HotkeyKeyCombo.SelectedItem = keys.Single(key => key.VirtualKey == current.Hotkey.VirtualKey);
        var choices = new List<DesktopMonitorChoice> { new(null, "Основной монитор (автоматически)") };
        foreach (var monitor in monitors.Where(monitor => monitor.Id is not null))
            if (choices.All(choice => !StringComparer.OrdinalIgnoreCase.Equals(choice.Id, monitor.Id))) choices.Add(monitor);
        if (desktop.Hud.MonitorId is { } savedMonitor && choices.All(choice => !StringComparer.OrdinalIgnoreCase.Equals(choice.Id, savedMonitor)))
            choices.Add(new(savedMonitor, "Отключённый монитор · " + savedMonitor));
        HudMonitorCombo.ItemsSource = choices;
        HudMonitorCombo.SelectedItem = choices.Single(choice => StringComparer.OrdinalIgnoreCase.Equals(choice.Id, desktop.Hud.MonitorId));
        DiagnosticsText.Text = diagnosticsSummary;
        if (sessions is not null)
        {
            workspacePanel = new(sessions, redactTitles);
            WorkspaceContent.Content = workspacePanel;
        }
        else WorkspaceContent.Content = new TextBlock { Text = "Хранилище рабочих пространств недоступно. Причина указана в диагностике.", TextWrapping = TextWrapping.Wrap, Margin = new(8) };
        UpdateInputStatus();
        Closed += OnClosed;
    }

    internal bool HasWorkspacePanel => workspacePanel is not null;
    internal string? HudSelectedMonitorId => (HudMonitorCombo.SelectedItem as DesktopMonitorChoice)?.Id;

    internal void RefreshRuntimeState(bool inputRunning, bool autostartEnabled)
    {
        if (closed) return;
        this.inputRunning = inputRunning;
        UpdateInputStatus();
        UpdateAutostartStatus(autostartEnabled);
    }

    internal void SelectSection(string section)
    {
        var selected = Sections.Items.OfType<TabItem>().FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Tag as string, section) ||
            StringComparer.OrdinalIgnoreCase.Equals(item.Header as string, section));
        if (selected is not null) Sections.SelectedItem = selected;
    }

    private static string Format(double value) => value.ToString("0.###############", CultureInfo.CurrentCulture);
    private static double Number(TextBox field, string name)
    {
        if ((!double.TryParse(field.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
            !double.TryParse(field.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) || !double.IsFinite(value))
            throw new ArgumentException(name + ": введите конечное число.");
        return value;
    }

    private HudPreferences ReadHud()
    {
        var delay = Number(HudVisibleText, "Время показа HUD");
        var fade = Number(HudFadeText, "Время затухания HUD");
        if (delay is < 0 or > 60) throw new ArgumentException("Время показа HUD: от 0 до 60 секунд.");
        if (fade is < 0 or > 10000) throw new ArgumentException("Затухание HUD: от 0 до 10000 мс.");
        return new(HudEnabledCheck.IsChecked == true, HudSelectedMonitorId, TimeSpan.FromSeconds(delay), TimeSpan.FromMilliseconds(fade));
    }

    private WorkspaceUserSettings ReadSettings()
    {
        var modifiers = InputModifiers.None;
        if (ControlModifierCheck.IsChecked == true) modifiers |= InputModifiers.Control;
        if (AltModifierCheck.IsChecked == true) modifiers |= InputModifiers.Alt;
        if (ShiftModifierCheck.IsChecked == true) modifiers |= InputModifiers.Shift;
        if (WindowsModifierCheck.IsChecked == true) modifiers |= InputModifiers.Windows;
        if ((modifiers & (InputModifiers.Control | InputModifiers.Alt)) == 0) throw new ArgumentException("Для аварийной комбинации выберите Ctrl или Alt.");
        var key = HotkeyKeyCombo.SelectedItem as HotkeyChoice ?? throw new ArgumentException("Выберите клавишу аварийной комбинации.");
        var retention = Number(RetentionText, "Сохранение скорости");
        var stopSpeed = Number(StopSpeedText, "Порог остановки");
        if (retention is < .5 or > .99) throw new ArgumentException("Сохранение скорости: от 0,5 до 0,99.");
        if (stopSpeed is < .001 or > 1) throw new ArgumentException("Порог остановки: от 0,001 до 1 px/мс.");
        var desktop = new DesktopPreferences(ReadHud(), new(InertiaEnabledCheck.IsChecked == true, retention, stopSpeed),
            Lines(ExcludedProcessesText.Text), Lines(ExcludedClassesText.Text), AutostartCheck.IsChecked == true, StartInputCheck.IsChecked == true);
        // The embedded spaces panel can save policy while this settings window remains open.
        var latest = sessions?.Settings ?? initial;
        return new(new(modifiers, key.VirtualKey), latest.LaunchPolicy, latest.AutoRestoreLastActive, desktop);
    }

    private static IEnumerable<string> Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim()).Where(line => line.Length > 0);

    private void SetBusy(bool value)
    {
        busy = value;
        Sections.IsEnabled = !value; SaveButton.IsEnabled = !value; CloseButton.IsEnabled = !value;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        try
        {
            var settings = ReadSettings(); SetBusy(true);
            var warning = await saveSettings(settings);
            if (!closed)
            {
                StatusText.Text = warning is null ? "Настройки сохранены и применены." : "Настройки сохранены. " + warning;
            }
        }
        catch (Exception error) { if (!closed) StatusText.Text = error.Message; }
        finally { if (!closed) SetBusy(false); }
    }

    private async void OnInputToggleClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var desired = !inputRunning;
        try
        {
            SetBusy(true); var message = await setInput(desired);
            if (closed) return;
            inputRunning = desired; UpdateInputStatus(); StatusText.Text = message;
        }
        catch (Exception error) { if (!closed) StatusText.Text = error.Message; }
        finally { if (!closed) SetBusy(false); }
    }

    private void UpdateInputStatus()
    {
        InputActualText.Text = "Сейчас управление " + (inputRunning ? "включено." : "приостановлено.");
        InputToggleButton.Content = inputRunning ? "Приостановить сейчас" : "Включить сейчас";
    }

    private void UpdateAutostartStatus(bool enabled) => AutostartActualText.Text =
        "Последняя проверка регистрации в Windows: " + (enabled ? "включена." : "выключена.");

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        try { preview(ReadHud()); StatusText.Text = "Временный предпросмотр HUD; настройки не сохранены."; }
        catch (Exception error) { StatusText.Text = error.Message; }
    }
    private void OnDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        try { showDiagnostics(); }
        catch (Exception error) { StatusText.Text = error.Message; }
    }
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !busy) { e.Handled = true; Close(); }
    }
    private void OnClosed(object? sender, EventArgs e)
    {
        closed = true; workspacePanel?.Dispose(); Closed -= OnClosed;
    }
}
