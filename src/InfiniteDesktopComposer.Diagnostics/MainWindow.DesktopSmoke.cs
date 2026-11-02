using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Overview;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private DesktopSmokeEvidence? _desktopSmoke;

    private async Task RunDesktopSmokeAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "IDC-desktop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var legacyPath = Path.Combine(directory, "recovery-v1.json");
        var readyPath = Path.Combine(directory, "ready.json");
        var token = Guid.NewGuid().ToString("N");
        var fixturePath = Path.GetFullPath(_options.FixtureExecutable!);
        var imageDirectory = Path.GetDirectoryName(_options.ScreenshotPath!)!;
        var imageName = Path.GetFileNameWithoutExtension(_options.ScreenshotPath!);
        var editorImage = Path.Combine(imageDirectory, imageName + "-editor.png");
        var zoomImage = Path.Combine(imageDirectory, imageName + "-zoom.png");
        var settingsImage = Path.Combine(imageDirectory, imageName + "-settings.png");
        var previewBaseline = WindowsDwmThumbnail.ActiveRegistrationCount;
        bool startupHidden = false, explicitPin = false, desktopZoom = false, tray = false, editorOpened = false, settingsOpened = false, panel = false, roundtrip = false,
            clean = false, ownership = false, moved = false, restored = false;
        int? pendingFinal = null;
        string? error = null;
        Process? child = null;
        long startTicks = 0;
        FixtureReady? ready = null;
        PixelRect[]? original = null;
        WorkspaceUserSettings? beforeSettings = null;
        HudSmokeEvidence? hud = null;

        void RecordFailure(Exception exception) => error = error is null
            ? exception.GetType().Name + ": " + exception.Message
            : error + " | cleanup: " + exception.GetType().Name + ": " + exception.Message;

        try
        {
            if (_input.IsRunning || !_options.SmokeTest || !_options.DesktopSmoke)
                throw new InvalidOperationException("Desktop smoke requires its isolated mode with global input disabled.");
            var start = new ProcessStartInfo(fixturePath) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "--fixture-server", "--ready-file", readyPath, "--token", token }) start.ArgumentList.Add(argument);
            child = Process.Start(start) ?? throw new InvalidOperationException("Owned desktop fixture did not start.");
            startTicks = child.StartTime.ToUniversalTime().Ticks;
            ready = await ReadSessionReadyAsync(readyPath, token, child.Id, startTicks);
            ownership = IsDesktopFixtureProcess(child, startTicks, fixturePath) && ready.Windows.All(window => window.Handle != 0);
            if (!ownership) throw new InvalidOperationException("Owned desktop fixture process identity is unverified.");
            original = ReadOwnedGeometry(ready);
            if (!original.SequenceEqual(ready.Windows.Select(window => window.Bounds)))
                throw new InvalidOperationException("Owned desktop fixture live geometry differs from readiness metadata.");

            InitializeDesktopShell();
            startupHidden = !IsVisible && System.Windows.Application.Current.Windows.OfType<Window>().All(window => !window.IsVisible);
            tray = _tray is { Visible: true } && _trayMenu is not null;
            await InitializeManagementAsync(legacyPath, useSqlite: true);
            if (_sessions is null || _workspaceStorage is null || _management is null)
                throw new InvalidOperationException("Isolated desktop SQLite coordinator did not initialize.");
            var enrolled = await _sessions.ManageNewAsync(ready.Windows.Select(window =>
                new WindowSelection(window.Handle, child.Id, fixturePath, window.ClassName)).ToArray());
            if (enrolled.Count != 2 || enrolled.Any(result => result.Outcome != MotionOutcome.Applied)
                || !_management.Snapshot.ManagedWindowIds.Order().SequenceEqual(enrolled.Select(result => result.WindowId).Order()))
                throw new InvalidOperationException("Desktop smoke admitted an unexpected managed-window set.");
            var snapshot = _controller.Snapshot;
            var shifted = snapshot.Session.Windows.Select(window => window.Move(new(
                new(window.Bounds.Position.X + 32, window.Bounds.Position.Y + 24), window.Bounds.Size))).ToArray();
            if (!_controller.Dispatch(new ReplaceManagedWindows(snapshot.Version, snapshot.Session.Workspace.Id, shifted)).Applied)
                throw new InvalidOperationException("Owned desktop fixture movement was rejected.");
            await _management.DrainAsync();
            moved = !ReadOwnedGeometry(ready).SequenceEqual(original);
            if (!moved) throw new InvalidOperationException("Owned desktop fixture movement was not observed.");

            await OpenDesktopEditorAsync();
            await OverviewIdleAsync();
            if (_overviewWindow is not { IsVisible: true } editor)
                throw new InvalidOperationException("Tray editor entry did not open its editor.");
            editor.SelectCard(enrolled[0].WindowId);
            await OverviewIdleAsync();
            editorOpened = editor.CardCount == 2 && editor.VisibleHandleCount == 8;
            SaveOverviewVisual(editor, editorImage);

            var pinnedId = enrolled[0].WindowId;
            var beforePin = ReadOwnedGeometry(ready);
            await ChangeDesktopPinAsync(new(pinnedId, true));
            await _management.DrainAsync();
            await OverviewIdleAsync();
            var pinned = _controller.Snapshot.Session.Windows.Single(window => window.Id == pinnedId).PinState is not null
                && ReadOwnedGeometry(ready).SequenceEqual(beforePin);
            if (_overviewWindow is { IsVisible: true } pinnedEditor)
            {
                pinnedEditor.SelectCard(pinnedId);
                await OverviewIdleAsync();
                pinned &= pinnedEditor.VisibleHandleCount == 0;
            }
            else pinned = false;
            await ChangeDesktopPinAsync(new(pinnedId, false));
            await _management.DrainAsync();
            await OverviewIdleAsync();
            explicitPin = pinned && _controller.Snapshot.Session.Windows.Single(window => window.Id == pinnedId).PinState is null
                && ReadOwnedGeometry(ready).SequenceEqual(beforePin);
            if (_overviewWindow is { IsVisible: true } unpinnedEditor)
            {
                unpinnedEditor.SelectCard(pinnedId);
                await OverviewIdleAsync();
                explicitPin &= unpinnedEditor.VisibleHandleCount == 8;
            }
            else explicitPin = false;

            desktopZoom = await RunDesktopZoomSmokeAsync(ready, pinnedId, zoomImage);

            beforeSettings = _sessions.Settings;
            var previousDesktop = beforeSettings.Desktop;
            // A disconnected choice proves that presenting a fallback does not erase stored monitor intent.
            var selectedMonitor = "IDC.desktop-smoke.disconnected." + token;
            var chosenHud = new HudPreferences(true, selectedMonitor, TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(650));
            var chosenDesktop = new DesktopPreferences(chosenHud, previousDesktop.Inertia,
                previousDesktop.ExcludedProcessNames, previousDesktop.ExcludedClassNames,
                previousDesktop.StartWithWindows, previousDesktop.StartInputOnLaunch);
            var chosen = new WorkspaceUserSettings(beforeSettings.Hotkey, beforeSettings.LaunchPolicy,
                beforeSettings.AutoRestoreLastActive, chosenDesktop);
            var warning = await SaveDesktopSettingsAsync(chosen);
            if (warning is not null) throw new InvalidOperationException("Isolated settings save reported: " + warning);
            var stored = await _workspaceStorage.GetSettingsAsync(CancellationToken.None);
            roundtrip = JsonSerializer.Serialize(stored) == JsonSerializer.Serialize(chosen)
                && JsonSerializer.Serialize(_sessions.Settings) == JsonSerializer.Serialize(chosen);
            OpenDesktopSettings("HUD");
            await OverviewIdleAsync();
            settingsOpened = _settingsWindow is { IsVisible: true };
            panel = _settingsWindow?.HasWorkspacePanel == true;
            roundtrip &= _settingsWindow?.HudSelectedMonitorId == selectedMonitor;
            if (_settingsWindow is { } settings)
            {
                SaveOverviewVisual(settings, settingsImage);
                settings.Close();
            }
            // Reopen through the same tray action and verify the persisted disconnected choice again.
            OpenDesktopSettings("Spaces");
            await OverviewIdleAsync();
            roundtrip &= _settingsWindow is { HasWorkspacePanel: true } reopened && reopened.HudSelectedMonitorId == selectedMonitor;
            _settingsWindow?.Close();
            await SaveDesktopSettingsAsync(beforeSettings);
            beforeSettings = null;
            _overviewWindow?.Close();
            await OverviewIdleAsync();
            hud = await HudSmokeProbe.RunAsync(ReadDesktopTopology);
            if (!startupHidden || !explicitPin || !desktopZoom || !tray || !editorOpened || !settingsOpened || !panel || !roundtrip || !hud.Passed)
                throw new InvalidOperationException("Desktop UI, settings persistence, or HUD evidence failed.");
        }
        catch (Exception exception) { RecordFailure(exception); }
        finally
        {
            try
            {
                _settingsWindow?.Close();
                _overviewWindow?.Close();
                await OverviewIdleAsync();
                if (beforeSettings is not null && _sessions is not null) await SaveDesktopSettingsAsync(beforeSettings);
            }
            catch (Exception exception) { RecordFailure(exception); }
            try { await CloseSessionsAsync(); }
            catch (Exception exception) { RecordFailure(exception); }
            try
            {
                if (_management is not null) await _management.RestoreAsync(false);
                await CloseManagementAsync();
                if (_workspaceStorage is not null)
                {
                    var recovery = await _workspaceStorage.RecoveryJournal.ReadAsync(CancellationToken.None);
                    pendingFinal = recovery.Document?.PendingEntries.Count;
                }
                if (ready is not null && original is not null && child is not null
                    && IsDesktopFixtureProcess(child, startTicks, fixturePath))
                    restored = ReadOwnedGeometry(ready).SequenceEqual(original);
            }
            catch (Exception exception) { RecordFailure(exception); }
            finally { _management = null; }
            try { await CloseSessionStorageAsync(); }
            catch (Exception exception) { RecordFailure(exception); }
            try { DisposeDesktopShell(); }
            catch (Exception exception) { RecordFailure(exception); }
            clean = pendingFinal == 0 && restored && !_managementCleanupFailed && !_input.IsRunning
                && _tray is null && _hud is null && _settingsWindow is null && _overviewWindow is null
                && WindowsDwmThumbnail.ActiveRegistrationCount == previewBaseline;
            if (child is not null)
            {
                try
                {
                    if (!child.HasExited)
                    {
                        if (!IsDesktopFixtureProcess(child, startTicks, fixturePath))
                            throw new InvalidOperationException("Refused to terminate an unverified desktop fixture process.");
                        child.Kill();
                        await child.WaitForExitAsync();
                    }
                }
                catch (Exception exception) { clean = false; RecordFailure(exception); }
                finally { child.Dispose(); }
            }
        }
        var passed = error is null && startupHidden && explicitPin && desktopZoom && tray && editorOpened && settingsOpened && panel && roundtrip && hud?.Passed == true
            && ownership && moved && restored && clean;
        _desktopSmoke = new(passed, tray, editorOpened, settingsOpened, panel, roundtrip, hud, clean, error,
            editorImage, settingsImage, ownership, moved && restored, pendingFinal, directory, startupHidden, explicitPin, desktopZoom, zoomImage);
        ManagementStatusText.Text = passed ? "Desktop smoke: PASS · трей, редактор, настройки, HUD и возврат окон"
            : "Desktop smoke: FAIL · " + (error ?? "cleanup/ownership evidence");
    }

    private static bool IsDesktopFixtureProcess(Process child, long startTicks, string executable)
    {
        try
        {
            return startTicks > 0 && !child.HasExited && child.StartTime.ToUniversalTime().Ticks == startTicks
                && StringComparer.OrdinalIgnoreCase.Equals(child.MainModule?.FileName, executable);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}

internal sealed record DesktopSmokeEvidence(bool Passed, bool TrayAvailable, bool EditorOpened, bool SettingsOpened,
    bool WorkspacePanelHosted, bool SettingsRoundTrip, HudSmokeEvidence? Hud, bool CleanShutdown, string? Error,
    string EditorScreenshotPath, string SettingsScreenshotPath, bool OwnedFixtureIdentityVerified,
    bool OwnedFixtureMovedAndRestored, int? FinalPendingRecoveryCount, string IsolatedDataDirectory,
    bool StartupHidden, bool ExplicitPinRoute, bool DesktopZoom, string DesktopZoomScreenshotPath)
{
    public bool ArbitraryUserWindowsMoved => false;
    public bool WpfLayoutScreenshotOnly => true;
    public bool LiveDwmOutputCaptured => false;
}
