using System.Windows;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private SettingsWindow? _settingsWindow;

    private void OpenDesktopSettings(string? section = null)
    {
        if (_closed) return;
        if (_settingsWindow is { IsVisible: true })
        { if (section is not null) _settingsWindow.SelectSection(section); _settingsWindow.Activate(); return; }
        var current = _sessions?.Settings ?? WorkspaceUserSettings.Default;
        var monitors = new List<DesktopMonitorChoice> { new(null, "Основной монитор") };
        var topology = ReadDesktopTopology();
        var index = 0;
        foreach (var monitor in topology.Monitors)
        {
            index++;
            if (monitor.PersistentId is { } id && !monitors.Any(choice => choice.Id == id))
                monitors.Add(new(id, $"Монитор {index}" + (monitor.IsPrimary ? " · основной" : "")));
        }
        bool actualAutostart;
        try { actualAutostart = _autostart?.IsEnabled == true; }
        catch { actualAutostart = false; }
        var summary = $"{ManagementStatusText.Text}\n{ManagementResultsText.Text}\n{InputStatusText.Text}";
        var settings = new SettingsWindow(_sessions, current, monitors, _input.IsRunning, actualAutostart,
            SaveDesktopSettingsAsync, SetDesktopInputAsync,
            prefs => { _hud?.Configure(prefs); _hud?.ShowStatus("Рабочее · Предпросмотр HUD"); },
            ShowDesktopDiagnostics, summary, _options.SmokeTest);
        _settingsWindow = settings;
        settings.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, settings)) _settingsWindow = null;
            if (!_closed) _hud?.Configure(_sessions?.Settings.Desktop.Hud ?? HudPreferences.Default);
        };
        if (section is not null) settings.SelectSection(section);
        settings.Show();
    }

    private async Task<string?> SaveDesktopSettingsAsync(WorkspaceUserSettings settings)
    {
        if (_sessions is null) throw new InvalidOperationException("Хранилище недоступно. Откройте диагностику.");
        var before = _sessions.Settings;
        var inertiaChanged = before.Desktop.Inertia != settings.Desktop.Inertia;
        if (inertiaChanged && _controller.Snapshot.Mode is ComposerMode.Overview or ComposerMode.Recovery)
            throw new InvalidOperationException("Для изменения инерции завершите черновик редактора или восстановление.");
        await _sessions.SaveSettingsAsync(settings, _lifetime.Token);
        var warnings = new List<string>();
        if (inertiaChanged)
        {
            var result = _controller.Dispatch(new UpdateInertiaSettings(settings.Desktop.Inertia));
            if (!result.Applied) warnings.Add(result.RejectionReason ?? "Инерция не применена к текущей операции.");
        }
        _motionPlatform?.UpdateUserExclusions(settings.Desktop.ExcludedProcessNames, settings.Desktop.ExcludedClassNames);
        _hud?.Configure(settings.Desktop.Hud);
        if (_input.IsRunning && before.Hotkey != settings.Hotkey)
        {
            try { await SetDesktopInputAsync(false); await SetDesktopInputAsync(true); }
            catch (Exception error) { warnings.Add(error.Message); }
        }
        try
        {
            if (_autostart is null) { if (settings.Desktop.StartWithWindows) warnings.Add("Автозапуск недоступен для текущего способа запуска."); }
            else if (_options.DataDirectory is not null)
            { if (settings.Desktop.StartWithWindows) warnings.Add("Автозапуск отдельного каталога данных не настроен."); }
            else if (!_options.SmokeTest && (before.Desktop.StartWithWindows != settings.Desktop.StartWithWindows ||
                settings.Desktop.StartWithWindows && !_autostart.IsEnabled)) _autostart.SetEnabled(settings.Desktop.StartWithWindows);
        }
        catch (Exception error) { warnings.Add("Автозапуск не применён: " + error.Message); }
        HotkeyControl.IsChecked = settings.Hotkey.Modifiers.HasFlag(InputModifiers.Control);
        HotkeyAlt.IsChecked = settings.Hotkey.Modifiers.HasFlag(InputModifiers.Alt);
        HotkeyShift.IsChecked = settings.Hotkey.Modifiers.HasFlag(InputModifiers.Shift);
        HotkeyLetter.SelectedItem = ((char)settings.Hotkey.VirtualKey).ToString();
        UpdateTray();
        try { _settingsWindow?.RefreshRuntimeState(_input.IsRunning, _autostart?.IsEnabled == true); }
        catch (Exception error) { warnings.Add("Состояние автозапуска не прочитано: " + error.Message); }
        return warnings.Count == 0 ? null : string.Join(" · ", warnings);
    }
}
