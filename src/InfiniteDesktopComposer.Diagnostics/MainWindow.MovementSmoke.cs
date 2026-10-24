using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private MovementSmokeEvidence? _movementSmoke;

    private async Task RunMovementSmokeAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "IDC-movement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var readyPath = Path.Combine(directory, "ready.json");
        var journal = Path.Combine(directory, "recovery-v1.json");
        var token = Guid.NewGuid().ToString("N");
        Process? child = null;
        long startTicks = 0;
        var steps = new List<MovementStep>();
        var passed = false;
        string? error = null;
        var focusPreserved = true;
        var counts = new List<int>();
        try
        {
            var start = new ProcessStartInfo(_options.FixtureExecutable!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "--fixture-server", "--ready-file", readyPath, "--token", token }) start.ArgumentList.Add(argument);
            child = Process.Start(start) ?? throw new InvalidOperationException("Fixture process not created.");
            startTicks = child.StartTime.ToUniversalTime().Ticks;
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (!File.Exists(readyPath))
            {
                if (child.HasExited || DateTime.UtcNow > deadline) throw new InvalidOperationException("Fixture readiness timeout.");
                await Task.Delay(40);
            }
            var fixture = JsonSerializer.Deserialize<FixtureReady>(await File.ReadAllTextAsync(readyPath))!;
            if (fixture.Token != token || fixture.ProcessId != child.Id || fixture.ProcessStartUtcTicks != startTicks || fixture.Windows.Length != 2
                || fixture.Windows.Select(window => window.Handle).Distinct().Count() != 2
                || fixture.Windows.Any(window => window.Handle == 0 || !window.ClassName.Contains(token, StringComparison.Ordinal) || !window.Title.Contains(token, StringComparison.Ordinal)))
                throw new InvalidOperationException("Owned fixture identity verification failed.");
            var selections = fixture.Windows.Select(window => new WindowSelection(window.Handle, child.Id,
                child.MainModule!.FileName, window.ClassName)).ToArray();
            var original = ReadOwnedGeometry(fixture);
            await InitializeManagementAsync(journal);
            if (_management is null || _management.Snapshot.State != ManagementState.Ready) throw new InvalidOperationException("Isolated engine not ready.");
            var managed = await _management.ManageAsync(selections);
            if (managed.Count != 2 || managed.Any(result => result.Outcome != MotionOutcome.Applied)) throw new InvalidOperationException("Owned windows not enrolled: " + string.Join(",", managed.Select(result => result.Outcome)));
            var ids = managed.Select(result => result.WindowId).ToArray();
            if (ids.Length != 2) throw new InvalidOperationException("Wrong managed count.");
            counts.Add(_management.Snapshot.PendingRecoveryCount);
            var foreground = GetForegroundWindow();
            var zOrder = fixture.Windows.Select(window => GetWindow((nint)window.Handle, 3)).ToArray(); // GW_HWNDPREV
            await PanOwnedAsync(200);
            var first = ReadOwnedGeometry(fixture);
            steps.Add(new("pan-200", first));
            if (!Moved(original[0], first[0], 200) || !Moved(original[1], first[1], 200)) throw new InvalidOperationException("Actual pan geometry is not 200px.");
            await _management.SetPinnedAsync(ids[1], true);
            await PanOwnedAsync(200);
            var second = ReadOwnedGeometry(fixture);
            steps.Add(new("pin-second-pan-200", second));
            if (!Moved(first[0], second[0], 200) || first[1] != second[1]) throw new InvalidOperationException("Pin sibling geometry mismatch.");
            await _management.SetPinnedAsync(ids[1], false);
            var unpinned = ReadOwnedGeometry(fixture);
            steps.Add(new("unpin-no-jump", unpinned));
            if (!second.SequenceEqual(unpinned)) throw new InvalidOperationException("Unpin jumped.");
            focusPreserved = GetForegroundWindow() == foreground && fixture.Windows.Select(window => GetWindow((nint)window.Handle, 3)).SequenceEqual(zOrder);
            counts.Add(_management.Snapshot.PendingRecoveryCount);
            _commandSink.RequestRecovery();
            await _management.RestoreAsync();
            await _management.DrainAsync();
            var restored = ReadOwnedGeometry(fixture);
            steps.Add(new("recovery", restored));
            counts.Add(_management.Snapshot.PendingRecoveryCount);
            passed = restored.SequenceEqual(original) && focusPreserved && counts.SequenceEqual(new[] { 2, 2, 0 }) && !_input.IsRunning;
        }
        catch (Exception exception) { error = exception.GetType().Name + ": " + exception.Message; }
        finally
        {
            // Dispose restores while the owned process is alive; never terminate an unverified/reused PID.
            await CloseManagementAsync();
            if (_managementCleanupFailed) passed = false;
            _management = null;
            if (child is not null)
            {
                try { if (!child.HasExited && child.StartTime.ToUniversalTime().Ticks == startTicks) { child.Kill(); await child.WaitForExitAsync(); } }
                finally { child.Dispose(); }
            }
        }
        _movementSmoke = new(passed, 200, focusPreserved, counts, steps, error, journal, false);
        ManagementStatusText.Text = passed ? "Movement smoke: PASS · только два окна дочерней фикстуры" : "Movement smoke: FAIL · " + error;
    }

    private async Task PanOwnedAsync(int pixels)
    {
        var gesture = Guid.NewGuid();
        await ObserveCommandAsync(new BeginPan(gesture, new ScreenPoint(0, 0)), snapshot => snapshot.Mode == ComposerMode.Panning, "movement-begin", null);
        await ObserveCommandAsync(new EndPan(gesture, new ScreenPoint(pixels, 0)), snapshot => snapshot.Mode == ComposerMode.Normal, "movement-end", null);
        await _management!.DrainAsync();
    }

    private PixelRect[] ReadOwnedGeometry(FixtureReady fixture)
    {
        var scan = _catalog.Scan(new DiagnosticOptions(Environment.ProcessId), CancellationToken.None);
        return fixture.Windows.Select(window => scan.Windows.Single(observation => (long)observation.Facts.Handle == window.Handle
            && observation.Facts.ProcessId == fixture.ProcessId && observation.Facts.ClassName == window.ClassName).Facts.Bounds
            ?? throw new InvalidOperationException("Owned fixture bounds unavailable.")).ToArray();
    }
    private static bool Moved(PixelRect before, PixelRect after, int delta) => after.Left == before.Left + delta && after.Right == before.Right + delta && before.Top == after.Top && before.Bottom == after.Bottom;
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
}

internal sealed record FixtureReady(string Token, int ProcessId, long ProcessStartUtcTicks, FixtureWindow[] Windows);
internal sealed record FixtureWindow(long Handle, string ClassName, string Title, PixelRect Bounds);
internal sealed record MovementStep(string Step, IReadOnlyList<PixelRect> Bounds);
internal sealed record MovementSmokeEvidence(bool Passed, int DragPixels, bool ForegroundAndZOrderPreserved,
    IReadOnlyList<int> PendingRecoveryCounts, IReadOnlyList<MovementStep> Steps, string? Error,
    string IsolatedJournalPath, bool ArbitraryUserWindowsMoved);
