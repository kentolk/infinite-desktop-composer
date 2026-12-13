using System.IO;
using System.Windows;
using System.Windows.Interop;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Desktop;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private Forms.NotifyIcon? _tray;
    private Forms.ContextMenuStrip? _trayMenu;
    private Forms.ToolStripMenuItem? _trayInput, _trayEditor;
    private HudWindow? _hud;
    private WindowsWindowMotionPlatform? _motionPlatform;
    private IAutostartService? _autostart;
    private bool _hostInitialized, _exitRequested;
    private Task? _hostStartupTask;
    private ComposerMode? _hudMode;
    private string? _hudWorkspace;
    internal void AllowSessionExit() => _exitRequested = true;
    internal void ShowInitialDiagnostics() => ShowDesktopDiagnostics();

    internal async Task StartDesktopSmokeHostAsync()
    {
        _hostInitialized = true;
        await RefreshAsync();
        await RunDesktopSmokeAsync();
        // Only the report view is shown at the end; startup itself has no visible host.
        Show();
        await SaveSmokeAndCloseAsync();
    }

    internal Task StartDesktopHostAsync() => _hostStartupTask ??= StartDesktopCoreAsync();

    private async Task StartDesktopCoreAsync()
    {
        if (_hostInitialized) return;
        _hostInitialized = true;
        // The tray is available even when opening the persistence store later fails.
        InitializeDesktopShell();
        try
        {
            await RefreshAsync();
            if (_closed) return;
            await InitializeManagementAsync();
            if (_closed) return;
            if (_sessions?.IsSettingsReady == true)
            {
                ApplyDesktopPreferences(_sessions.Settings.Desktop);
                if (_sessions.Settings.Desktop.StartInputOnLaunch && !_startupSessionPending)
                    await SetDesktopInputAsync(true);
            }
            if (_startupSessionPending) DesktopFeedback("Нужно подтверждение восстановления. Откройте «Вернуть окна» в трее.");
            else if (_sessions?.IsSettingsReady != true) DesktopFeedback(ManagementStatusText.Text);
            else _hud?.ShowStatus(_sessions.ActiveDefinition?.Session.Workspace.Name ?? "Рабочее");
        }
        catch (Exception error) { DesktopFeedback("Запуск: " + error.Message); }
        UpdateTray();
    }

    private void InitializeDesktopShell()
    {
        if (_tray is not null) return;
        // This diagnostic path deliberately avoids DesktopFeedback, which publishes to the HUD again.
        _hud = new HudWindow(ReadDesktopTopology, error => ManagementResultsText.Text = "HUD недоступен: " + error.Message);
        try { _autostart = new WindowsUserAutostartService(DesktopExecutablePath()); }
        catch (Exception error) { ManagementResultsText.Text = "Автозапуск недоступен: " + error.Message; }
        var menu = new Forms.ContextMenuStrip
        {
            BackColor = Drawing.Color.FromArgb(27, 31, 45),
            ForeColor = Drawing.Color.FromArgb(232, 235, 247),
            Renderer = new DesktopMenuRenderer()
        };
        Forms.ToolStripMenuItem Item(string text, Func<Task> action)
        {
            var item = new Forms.ToolStripMenuItem(text);
            item.Click += (_, _) => { _ = Dispatcher.InvokeAsync(() => RunDesktopActionAsync(action)); };
            menu.Items.Add(item); return item;
        }
        _trayEditor = Item("Редактор раскладки", OpenDesktopEditorAsync);
        Item("Настройки", () => { OpenDesktopSettings(); return Task.CompletedTask; });
        Item("Пространства и раскладки", () => { OpenDesktopSettings("Spaces"); return Task.CompletedTask; });
        menu.Items.Add(new Forms.ToolStripSeparator());
        _trayInput = Item("Включить управление · СКМ / Alt + СКМ", async () => await SetDesktopInputAsync(!_input.IsRunning));
        Item("Вернуть окна / Recovery", RecoverDesktopAsync);
        Item("Диагностика", () => { ShowDesktopDiagnostics(); return Task.CompletedTask; });
        menu.Items.Add(new Forms.ToolStripSeparator());
        Item("Выход с возвратом окон", () => { RequestDesktopExit(); return Task.CompletedTask; });
        menu.Opening += (_, _) => UpdateTray();
        _trayMenu = menu;
        _tray = new Forms.NotifyIcon
        {
            Icon = (Drawing.Icon)Drawing.SystemIcons.Application.Clone(),
            ContextMenuStrip = menu,
            Text = "Infinite Desktop Composer",
            Visible = true
        };
        _tray.DoubleClick += (_, _) => { _ = Dispatcher.InvokeAsync(() => RunDesktopActionAsync(OpenDesktopEditorAsync)); };
        _tray.BalloonTipClicked += (_, _) => { _ = Dispatcher.InvokeAsync(ShowDesktopDiagnostics); };
        UpdateTray();
    }

    private async Task RunDesktopActionAsync(Func<Task> action)
    {
        if (_closed) return;
        try { await action(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { DesktopFeedback(error.Message); }
        finally { UpdateTray(); }
    }

    private void UpdateTray()
    {
        if (_tray is null) return;
        var name = _sessions?.ActiveDefinition?.Session.Workspace.Name ?? "Infinite Desktop Composer";
        _tray.Text = (name.Length > 40 ? name[..40] : name) + (_input.IsRunning ? " · управление" : " · пауза");
        if (_trayInput is not null) _trayInput.Text = _input.IsRunning ? "Приостановить управление" : "Включить управление · СКМ / Alt + СКМ";
        if (_trayEditor is not null) _trayEditor.Enabled = !_closed && _management is not null && _sessions is not null;
    }

    private void DesktopFeedback(string message)
    {
        if (_closed) return;
        ManagementResultsText.Text = message;
        _hud?.ShowStatus(message);
        if (_tray is not null && !_options.SmokeTest)
        {
            _tray.BalloonTipTitle = "Infinite Desktop Composer";
            _tray.BalloonTipText = message.Length > 220 ? message[..220] : message;
            _tray.ShowBalloonTip(5000);
        }
    }

    private void UpdateDesktopHud(ComposerSnapshot snapshot)
    {
        if (_hud is null || _options.SmokeTest || _closed) return;
        var name = snapshot.Session.Workspace.Name;
        if (_hudMode == snapshot.Mode && _hudWorkspace == name) return;
        _hudMode = snapshot.Mode; _hudWorkspace = name;
        var mode = snapshot.Mode switch
        {
            ComposerMode.Panning => "Холст",
            ComposerMode.Inertia => "Инерция",
            ComposerMode.Overview => "Редактор",
            ComposerMode.Recovery => "Возврат окон",
            _ => _input.IsRunning ? "Управление" : "Пауза"
        };
        _hud.ShowStatus(name + " · " + mode);
        UpdateTray();
    }

    private DesktopTopology ReadDesktopTopology() =>
        (_motionPlatform ?? new WindowsWindowMotionPlatform(new(Environment.ProcessId))).ReadPlacementTopology();

    /// <summary>Maps a physical virtual-desktop point to the monitor key that owns it; gaps resolve to null (fallback camera).</summary>
    private string? ResolveMonitorKey(ScreenPoint pointer)
    {
        foreach (var monitor in ReadDesktopTopology().Monitors)
            if (monitor.Bounds.Left <= pointer.X && pointer.X < monitor.Bounds.Right &&
                monitor.Bounds.Top <= pointer.Y && pointer.Y < monitor.Bounds.Bottom)
                return monitor.PersistentId ?? monitor.RuntimeId;
        return null;
    }

    private DiagnosticOptions DesktopDiagnosticOptions()
    {
        var prefs = _sessions?.Settings.Desktop ?? DesktopPreferences.Default;
        return new(Environment.ProcessId, prefs.ExcludedProcessNames, prefs.ExcludedClassNames);
    }

    private void ApplyDesktopPreferences(DesktopPreferences preferences)
    {
        var current = _controller.Dispatch(new UpdateInertiaSettings(preferences.Inertia));
        if (!current.Applied && _controller.Snapshot.Mode is not (ComposerMode.Overview or ComposerMode.Recovery))
            throw new InvalidOperationException(current.RejectionReason ?? "Не удалось применить настройки инерции.");
        _motionPlatform?.UpdateUserExclusions(preferences.ExcludedProcessNames, preferences.ExcludedClassNames);
        _hud?.Configure(preferences.Hud);
    }

    private async Task<string> SetDesktopInputAsync(bool enabled)
    {
        if (_closed) throw new InvalidOperationException("Приложение завершает работу.");
        if (_options.SmokeTest && enabled) throw new InvalidOperationException("Проверка интерфейса не включает глобальный ввод.");
        if (enabled && (_sessions?.IsSettingsReady != true || _management?.Snapshot.State is not (ManagementState.Ready or ManagementState.Managing) || _startupSessionPending))
            throw new InvalidOperationException("Сначала разрешите восстановление или ошибку хранилища.");
        await _inputLifecycle.WaitAsync(_lifetime.Token);
        try
        {
            if (!enabled) { CancelDesktopZoom(); await _input.StopAsync(); InputStatusText.Text = "Ввод выключен"; }
            else
            {
                var result = await _input.StartAsync(new GlobalInputOptions(_sessions!.Settings.Hotkey), _lifetime.Token);
                if (!result.Started) throw new InvalidOperationException("Ввод не включён: " + result.Message + " · код " + result.NativeError);
                InputStatusText.Text = "Ввод включён · СКМ на рабочем столе / Alt + СКМ";
            }
        }
        finally { _inputLifecycle.Release(); SetInputControls(); UpdateTray(); }
        _hud?.ShowStatus(enabled ? "Управление включено · СКМ и колесо на рабочем столе" : "Управление приостановлено");
        return InputStatusText.Text;
    }

    private async Task RecoverDesktopAsync()
    {
        if (_management is null) { ShowDesktopDiagnostics(); return; }
        var startup = _management.Snapshot.State == ManagementState.RecoveryRequired;
        if (startup && MessageBox.Show("Вернуть исходное положение окон предыдущего запуска?", "Восстановление",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RestoreManagedAndResumeAsync(startup);
        DesktopFeedback(_management.Snapshot.PendingRecoveryCount == 0 ? "Возврат окон завершён" : "Часть окон не возвращена. Подробности в диагностике.");
    }

    private void ShowDesktopDiagnostics()
    {
        if (_closed) return;
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        Activate(); StartCandidateRefresh();
    }

    private void RequestDesktopExit()
    {
        if (_closed) return;
        _exitRequested = true; Close();
    }

    private void DisposeDesktopShell()
    {
        _hud?.Dispose(); _hud = null;
        if (_tray is not null)
        {
            _tray.Visible = false;
            var icon = _tray.Icon; _tray.Dispose(); icon?.Dispose(); _tray = null;
        }
        _trayMenu?.Dispose(); _trayMenu = null;
    }

    private static string DesktopExecutablePath()
    {
        // Assembly.Location is empty in single-file apps; ProcessPath is the reliable executable source.
        var process = Environment.ProcessPath;
        if (process is not null && !string.Equals(Path.GetFileName(process), "dotnet.exe", StringComparison.OrdinalIgnoreCase)) return process;
        throw new InvalidOperationException("Запустите приложение через его .exe для настройки автозапуска.");
    }

    private sealed class DesktopMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        internal DesktopMenuRenderer() : base(new DesktopMenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        { e.TextColor = e.Item.Enabled ? Drawing.Color.FromArgb(232, 235, 247) : Drawing.Color.FromArgb(145, 151, 171); base.OnRenderItemText(e); }
    }
    private sealed class DesktopMenuColors : Forms.ProfessionalColorTable
    {
        public override Drawing.Color MenuItemSelected => Drawing.Color.FromArgb(48, 54, 82);
        public override Drawing.Color MenuItemBorder => Drawing.Color.FromArgb(166, 173, 255);
        public override Drawing.Color ToolStripDropDownBackground => Drawing.Color.FromArgb(27, 31, 45);
        public override Drawing.Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Drawing.Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Drawing.Color ImageMarginGradientEnd => ToolStripDropDownBackground;
        public override Drawing.Color MenuBorder => Drawing.Color.FromArgb(57, 65, 91);
    }
}
