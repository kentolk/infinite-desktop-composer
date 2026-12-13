using InfiniteDesktopComposer.Application.Diagnostics;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow : Window
{
    private readonly IWindowCatalog _catalog;
    private readonly HostOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _refreshing;
    private bool _closed;
    private WindowScanResult? _lastResult;
    private string? _scanErrorType;

    internal MainWindow(IWindowCatalog catalog, HostOptions options)
    {
        _catalog = catalog;
        _options = options;
        InitializeComponent();
        InitializeControl();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hostInitialized) return;
        _hostInitialized = true;
        await RefreshAsync();
        if (!_options.SmokeTest) await InitializeManagementAsync();
        StartCandidateRefresh();
        if (_options.SmokeTest && !_closed)
        {
            if (_options.ControlSmoke)
            {
                await RunControlSmokeAsync();
            }
            if (_options.GeometrySmoke) await RunGeometrySmokeAsync();
            if (_options.MovementSmoke) await RunMovementSmokeAsync();
            if (_options.OverviewSmoke) await RunOverviewSmokeAsync();
            if (_options.SessionSmoke) await RunSessionSmokeAsync();
            if (_options.DesktopSmoke) await RunDesktopSmokeAsync();
            await SaveSmokeAndCloseAsync();
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync(bool automatic = false)
    {
        // All entry points run on this dispatcher; this gate has no check/set race.
        if (_refreshing || _closed)
        {
            return;
        }

        _refreshing = true;
        RefreshButton.IsEnabled = false;
        if (!automatic) StatusText.Text = "Чтение сведений Windows…";
        var stopwatch = Stopwatch.StartNew();
        var token = _lifetime.Token;
        try
        {
            var options = DesktopDiagnosticOptions();
            var result = await Task.Run(() => _catalog.Scan(options, token), token);
            if (_closed || token.IsCancellationRequested)
            {
                return;
            }

            _lastResult = result;
            _scanErrorType = null;
            // Read selection after awaiting the scan: a user can change it while Windows
            // is being inspected. Restore only matching current HWND/process/path/class rows.
            var selected = WindowsGrid.SelectedItems.Cast<WindowRow>().Select(row => row.RefreshIdentity).ToHashSet();
            var rows = result.Windows
                .OrderByDescending(window => window.Decision.IsCandidate)
                .ThenBy(window => window.Facts.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(window => new WindowRow(window, _options.SmokeTest)).ToArray();
            WindowsGrid.ItemsSource = rows;
            foreach (var row in rows.Where(row => selected.Contains(row.RefreshIdentity))) WindowsGrid.SelectedItems.Add(row);
            MonitorsGrid.ItemsSource = result.Monitors
                .OrderByDescending(monitor => monitor.IsPrimary)
                .Select(monitor => new MonitorRow(monitor)).ToArray();
            ErrorsGrid.ItemsSource = result.Failures.Select(failure => new FailureRow(failure)).ToArray();
            ErrorsExpander.Header = $"Ошибки отдельных запросов: {result.Failures.Count}";
            var candidates = result.Windows.Count(window => window.Decision.IsCandidate);
            SummaryText.Text = $"Окон: {result.Windows.Count}   ·   Кандидатов: {candidates}   ·   Исключено: {result.Windows.Count - candidates}   ·   Мониторов: {result.Monitors.Count}";
            RenderGeometry(_store.Snapshot.Session.Camera.Fallback);
            StatusText.Text = $"Снимок {DateTime.Now:HH:mm:ss} · {stopwatch.ElapsedMilliseconds} мс · DPI мониторов измерен отдельным невидимым PMv2-окном."
                + (_options.SmokeTest ? " · Заголовки скрыты в smoke-снимке." : string.Empty);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Closing cancels the scan and no continuation touches the closed view.
        }
        catch (Exception exception)
        {
            if (!_closed)
            {
                _lastResult = null;
                _scanErrorType = exception.GetType().Name;
                SummaryText.Text = "Снимок недоступен";
                StatusText.Text = $"Ошибка чтения: {_scanErrorType}. Можно повторить запрос.";
            }
        }
        finally
        {
            _refreshing = false;
            if (!_closed)
            {
                RefreshButton.IsEnabled = !_options.SmokeTest;
            }
        }
    }

    private async Task SaveSmokeAndCloseAsync()
    {
        var exitCode = 1;
        try
        {
            // Wait for bindings, virtualization and layout before capturing only this WPF visual.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            if (_closed)
            {
                return;
            }

            UpdateLayout();
            var result = _lastResult;
            var meaningful = result is not null && result.Windows.Count > 0 && result.Monitors.Count > 0;
            var report = new
            {
                schemaVersion = _options.DesktopSmoke ? 4 : 3,
                movementSmokeRequested = _options.MovementSmoke,
                movementSmoke = _movementSmoke,
                overviewSmokeRequested = _options.OverviewSmoke,
                overviewSmoke = _overviewSmoke,
                sessionSmokeRequested = _options.SessionSmoke,
                sessionSmoke = _sessionSmoke,
                desktopSmokeRequested = _options.DesktopSmoke,
                desktopSmoke = _desktopSmoke,
                geometrySmokeRequested = _options.GeometrySmoke,
                geometrySmoke = _geometrySmoke,
                inputStarted = _input.IsRunning,
                controlSmokeRequested = _options.ControlSmoke,
                controlSmoke = _controlSmoke,
                capturedAtUtc = DateTimeOffset.UtcNow,
                scanSucceeded = result is not null,
                meaningfulRowsLoaded = meaningful,
                windowCount = result?.Windows.Count ?? 0,
                candidateCount = result?.Windows.Count(window => window.Decision.IsCandidate) ?? 0,
                monitorCount = result?.Monitors.Count ?? 0,
                isolatedFailureCount = result?.Failures.Count ?? 0,
                fatalErrorType = _scanErrorType,
                userWindowTitlesIncluded = false,
                screenshotTitlesRedacted = true,
                monitorDpiMeasured = result is not null && result.Monitors.All(m => m.EffectiveDpiX > 0 && m.EffectiveDpiY > 0),
                exclusions = result?.Windows.SelectMany(window => window.Decision.Reasons)
                    .GroupBy(reason => reason).ToDictionary(group => group.Key.ToString(), group => group.Count()),
                monitors = result?.Monitors.Select(monitor => new
                {
                    runtimeDeviceName = monitor.DeviceName,
                    bounds = monitor.Bounds,
                    workArea = monitor.WorkArea,
                    isPrimary = monitor.IsPrimary,
                    effectiveDpiX = monitor.EffectiveDpiX,
                    effectiveDpiY = monitor.EffectiveDpiY,
                    persistentIdentityAvailable = monitor.PersistentDeviceId is not null
                }),
                failuresByOperation = result?.Failures.GroupBy(failure => new { failure.Operation, failure.NativeError })
                    .Select(group => new { group.Key.Operation, group.Key.NativeError, count = group.Count() })
            };

            EnsureParentDirectory(_options.ReportPath!);
            EnsureParentDirectory(_options.ScreenshotPath!);
            await File.WriteAllTextAsync(_options.ReportPath!, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            if (_closed)
            {
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(this);
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY)),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(this);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(_options.ScreenshotPath!))
            {
                png.Save(stream);
            }

            exitCode = meaningful && (!_options.ControlSmoke || _controlSmoke?.Passed == true) && (!_options.GeometrySmoke || _geometrySmoke?.Passed == true) && (!_options.MovementSmoke || _movementSmoke?.Passed == true) && (!_options.OverviewSmoke || _overviewSmoke?.Passed == true) && (!_options.SessionSmoke || _sessionSmoke?.Passed == true) && (!_options.DesktopSmoke || _desktopSmoke?.Passed == true) && !_input.IsRunning ? 0 : 1;
        }
        catch (Exception)
        {
            // Missing report/image and a nonzero exit distinguish failed evidence generation.
            exitCode = 1;
        }
        finally
        {
            if (!_closed)
            {
                ((App)System.Windows.Application.Current).FinishSmoke(exitCode);
            }
        }
    }

    private static void EnsureParentDirectory(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is not null)
        {
            Directory.CreateDirectory(parent);
        }
    }

}

internal sealed class WindowRow(WindowDiagnostic window, bool redactTitle)
{
    internal (nint Handle, int ProcessId, string? ExecutablePath, string ClassName) RefreshIdentity =>
        (Facts.Handle, Facts.ProcessId, Facts.ExecutablePath, Facts.ClassName);
    public InfiniteDesktopComposer.Application.Management.WindowSelection? Selection => IsCandidate && !string.IsNullOrWhiteSpace(Facts.ExecutablePath)
        ? new((long)Facts.Handle, Facts.ProcessId, Facts.ExecutablePath, Facts.ClassName) : null;
    private WindowFacts Facts => window.Facts;
    public bool IsCandidate => window.Decision.IsCandidate;
    public string Status => IsCandidate ? "Кандидат" : "Исключено";
    public string ProcessName => string.IsNullOrWhiteSpace(Facts.ProcessName) ? "недоступен" : Facts.ProcessName;
    public string Title => redactTitle ? "[скрыт для smoke]" : string.IsNullOrWhiteSpace(Facts.Title) ? "(без заголовка)" : Facts.Title;
    public string ClassName => Facts.ClassName;
    public int ProcessId => Facts.ProcessId;
    public string Handle => DisplayValue.Handle(Facts.Handle);
    public string Bounds => DisplayValue.Rect(Facts.Bounds);
    public string FrameBounds => DisplayValue.Rect(Facts.FrameBounds);
    public string Dpi => Facts.Dpi == 0 ? "неизвестен" : Facts.Dpi.ToString();
    public string Reasons => IsCandidate ? "Признаков исключения не обнаружено" : string.Join("; ", window.Decision.Reasons.Select(ReasonText));
    public string State => Facts.IsMinimized ? "Свёрнуто" : Facts.IsMaximized ? "Развёрнуто" : "Обычное";
    public string Detail => $"{Reasons}\nКласс: {ClassName}\nВнешние: {Bounds}\nDWM: {FrameBounds}\nЗащита процесса: {Facts.ProcessProtection}; захват: {Facts.CaptureProtection}\nДоступ: {Facts.Access}; повышенные права: {(Facts.HasHigherIntegrity is null ? "неизвестно" : Facts.HasHigherIntegrity.Value ? "да" : "нет")}";

    private static string ReasonText(WindowExclusionReason reason) => reason switch
    {
        WindowExclusionReason.OwnProcess => "Окно диагностики",
        WindowExclusionReason.System => "Системное окно",
        WindowExclusionReason.Hidden => "Невидимое",
        WindowExclusionReason.Cloaked => "Скрыто DWM",
        WindowExclusionReason.UnknownCloaking => "Состояние DWM неизвестно",
        WindowExclusionReason.OwnedOrDialog => "Зависимое / диалог",
        WindowExclusionReason.ToolWindow => "Служебное окно",
        WindowExclusionReason.NoActivate => "Без активации",
        WindowExclusionReason.Disabled => "Отключено",
        WindowExclusionReason.ChildWindow => "Дочернее",
        WindowExclusionReason.Protected => "Защищено",
        WindowExclusionReason.UnknownProtection => "Защита неизвестна",
        WindowExclusionReason.Restricted => "Доступ ограничен",
        WindowExclusionReason.HigherIntegrity => "Повышенные права",
        WindowExclusionReason.UnknownIntegrity => "Уровень прав неизвестен",
        WindowExclusionReason.Excluded => "Правило исключения",
        WindowExclusionReason.InvalidGeometry => "Недопустимые границы",
        WindowExclusionReason.Unavailable => "Сведения недоступны",
        _ => reason.ToString()
    };
}

internal sealed class MonitorRow(MonitorDiagnostic monitor)
{
    public string DeviceName => monitor.DeviceName;
    public string Handle => DisplayValue.Handle(monitor.Handle);
    public string Dpi => monitor.EffectiveDpiX is { } x && monitor.EffectiveDpiY is { } y ? $"{x} × {y}" : "неизвестен";
    public string Primary => monitor.IsPrimary ? "Да" : "Нет";
    public string Bounds => DisplayValue.Rect(monitor.Bounds);
    public string WorkArea => DisplayValue.Rect(monitor.WorkArea);
    public string PersistentDeviceId => monitor.PersistentDeviceId ?? "Недоступен";
}

internal sealed class FailureRow(ProbeFailure failure)
{
    public string Handle => failure.Handle is { } handle ? DisplayValue.Handle(handle) : "—";
    public string Operation => failure.Operation;
    public string NativeError => failure.NativeError?.ToString() ?? "—";
    public string Message => failure.Message;
}

internal static class DisplayValue
{
    public static string Handle(nint value) => $"0x{unchecked((nuint)value):X}";
    public static string Rect(PixelRect? rect) => rect is { } value
        ? $"({value.Left}, {value.Top})–({value.Right}, {value.Bottom})"
        : "Недоступны";
}
