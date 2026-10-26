using InfiniteDesktopComposer.Infrastructure.Windows;
using System.IO;
using System.Windows;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class App : System.Windows.Application
{
    private int? _smokeExitCode;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var options = HostOptions.Parse(e.Args);
            _smokeExitCode = options.SmokeTest ? 1 : null;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var host = new MainWindow(new WindowsWindowCatalog(), options);
            MainWindow = host;
            host.Closed += (_, _) => Shutdown();
            SessionEnding += (_, _) => host.AllowSessionExit();
            if (options.DesktopSmoke) await host.StartDesktopSmokeHostAsync();
            else if (options.SmokeTest) host.Show();
            else
            {
                await host.StartDesktopHostAsync();
                if (options.Diagnostics) host.ShowInitialDiagnostics();
            }
        }
        catch (ArgumentException)
        {
            // A GUI executable must still provide a machine-readable invalid-CLI outcome.
            Shutdown(2);
        }
        catch (Exception error)
        {
            MessageBox.Show("Запуск не завершён: " + error.Message, "Infinite Desktop Composer", MessageBoxButton.OK, MessageBoxImage.Error);
            if (MainWindow is MainWindow host) host.ShowInitialDiagnostics();
            else Shutdown(1);
        }
    }

    internal void FinishSmoke(int exitCode)
    {
        _smokeExitCode = exitCode;
        // Closing is asynchronous: let the window stop native input and the command worker first.
        MainWindow.Close();
    }

    internal void MarkSmokeFailed() => _smokeExitCode = 1;

    protected override void OnExit(ExitEventArgs e)
    {
        // Closing the host during an unfinished smoke must never produce success.
        if (_smokeExitCode is { } exitCode)
        {
            e.ApplicationExitCode = exitCode;
        }

        base.OnExit(e);
    }
}

internal sealed record HostOptions(bool SmokeTest, string? ReportPath, string? ScreenshotPath, bool ControlSmoke = false, bool GeometrySmoke = false, bool MovementSmoke = false, string? FixtureExecutable = null, bool OverviewSmoke = false, bool SessionSmoke = false, bool DesktopSmoke = false, bool Diagnostics = false, string? DataDirectory = null)
{
    public static HostOptions Parse(string[] args)
    {
        var smokeTest = false;
        var controlSmoke = false;
        var geometrySmoke = false;
        var movementSmoke = false;
        var overviewSmoke = false;
        var sessionSmoke = false;
        var desktopSmoke = false;
        var diagnostics = false;
        string? dataDirectory = null;
        string? fixture = null;
        string? report = null;
        string? screenshot = null;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--smoke-test" when !smokeTest:
                    smokeTest = true;
                    break;
                case "--control-smoke" when !controlSmoke:
                    controlSmoke = true;
                    break;
                case "--geometry-smoke" when !geometrySmoke:
                    geometrySmoke = true;
                    break;
                case "--movement-smoke" when !movementSmoke:
                    movementSmoke = true;
                    break;
                case "--overview-smoke" when !overviewSmoke:
                    overviewSmoke = true;
                    break;
                case "--session-smoke" when !sessionSmoke:
                    sessionSmoke = true;
                    break;
                case "--desktop-smoke" when !desktopSmoke:
                    desktopSmoke = true;
                    break;
                case "--diagnostics" when !diagnostics:
                    diagnostics = true;
                    break;
                case "--data-directory" when dataDirectory is null && index + 1 < args.Length:
                    var supplied = args[++index];
                    if (!Path.IsPathFullyQualified(supplied)) throw new ArgumentException("Data directory must be absolute.");
                    dataDirectory = Path.GetFullPath(supplied);
                    break;
                case "--fixture-executable" when fixture is null && index + 1 < args.Length:
                    fixture = Path.GetFullPath(args[++index]);
                    break;
                case "--report" when report is null && index + 1 < args.Length:
                    report = Path.GetFullPath(args[++index]);
                    break;
                case "--screenshot" when screenshot is null && index + 1 < args.Length:
                    screenshot = Path.GetFullPath(args[++index]);
                    break;
                default:
                    throw new ArgumentException("Unsupported diagnostics option.");
            }
        }

        if (((controlSmoke || geometrySmoke || movementSmoke || overviewSmoke || sessionSmoke || desktopSmoke) && !smokeTest) || (new[] {controlSmoke, geometrySmoke, movementSmoke, overviewSmoke, sessionSmoke, desktopSmoke}.Count(value => value) > 1)
            || (movementSmoke || overviewSmoke || sessionSmoke || desktopSmoke) != (fixture is not null) || (fixture is not null && !File.Exists(fixture))
            || (smokeTest && (diagnostics || dataDirectory is not null))
            || smokeTest != (report is not null && screenshot is not null)
            || (!smokeTest && (report is not null || screenshot is not null))
            || (report is not null && string.Equals(report, screenshot, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Smoke requires separate --report and --screenshot paths.");
        }

        return new HostOptions(smokeTest, report, screenshot, controlSmoke, geometrySmoke, movementSmoke, fixture, overviewSmoke, sessionSmoke, desktopSmoke, diagnostics, dataDirectory);
    }
}
