using InfiniteDesktopComposer.Infrastructure.Windows;
using System.IO;
using System.Windows;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class App : System.Windows.Application
{
    private int? _smokeExitCode;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var options = HostOptions.Parse(e.Args);
            _smokeExitCode = options.SmokeTest ? 1 : null;
            MainWindow = new MainWindow(new WindowsWindowCatalog(), options);
            MainWindow.Show();
        }
        catch (ArgumentException)
        {
            // A GUI executable must still provide a machine-readable invalid-CLI outcome.
            Shutdown(2);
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

internal sealed record HostOptions(bool SmokeTest, string? ReportPath, string? ScreenshotPath, bool ControlSmoke = false, bool GeometrySmoke = false, bool MovementSmoke = false, string? FixtureExecutable = null, bool OverviewSmoke = false, bool SessionSmoke = false)
{
    public static HostOptions Parse(string[] args)
    {
        var smokeTest = false;
        var controlSmoke = false;
        var geometrySmoke = false;
        var movementSmoke = false;
        var overviewSmoke = false;
        var sessionSmoke = false;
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

        if (((controlSmoke || geometrySmoke || movementSmoke || overviewSmoke || sessionSmoke) && !smokeTest) || (new[] {controlSmoke, geometrySmoke, movementSmoke, overviewSmoke, sessionSmoke}.Count(value => value) > 1)
            || (movementSmoke || overviewSmoke || sessionSmoke) != (fixture is not null) || (fixture is not null && !File.Exists(fixture))
            || smokeTest != (report is not null && screenshot is not null)
            || (!smokeTest && (report is not null || screenshot is not null))
            || (report is not null && string.Equals(report, screenshot, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Smoke requires separate --report and --screenshot paths.");
        }

        return new HostOptions(smokeTest, report, screenshot, controlSmoke, geometrySmoke, movementSmoke, fixture, overviewSmoke, sessionSmoke);
    }
}
