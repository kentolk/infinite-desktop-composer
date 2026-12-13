using System.Diagnostics;
using System.IO;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

namespace InfiniteDesktopComposer.WindowProbes;

/// <summary>Crash experiment accepts only the live, token-identified windows of the separate fixture server.</summary>
internal static class MovementCrashDriver
{
    internal static async Task<int> Run(string[] args)
    {
        if (args.Length != 7 || args[0] != "--movement-crash-driver" || args[1] != "--fixture-ready" ||
            args[3] != "--journal" || args[5] != "--moved-file" || args.Where((_, i) => i is 2 or 4 or 6).Any(p => !Path.IsPathFullyQualified(p))) return 2;
        try
        {
            using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(args[2]));
            var root = ready.RootElement;
            var token = root.GetProperty("Token").GetString()!;
            if (!Guid.TryParseExact(token, "N", out _)) return 3;
            var pid = root.GetProperty("ProcessId").GetInt32();
            using var fixture = Process.GetProcessById(pid);
            if (fixture.StartTime.ToUniversalTime().Ticks != root.GetProperty("ProcessStartUtcTicks").GetInt64()) return 3;
            var executable = fixture.MainModule!.FileName;
            if (!StringComparer.OrdinalIgnoreCase.Equals(executable, Environment.ProcessPath)) return 3;
            var platform = new WindowsWindowMotionPlatform(new DiagnosticOptions(Environment.ProcessId));
            var selections = new List<WindowSelection>();
            foreach (var item in root.GetProperty("Windows").EnumerateArray())
            {
                var handle = item.GetProperty("Handle").GetInt64();
                Native.GetWindowThreadProcessId((nint)handle, out var owner);
                var className = item.GetProperty("ClassName").GetString()!;
                if (owner != pid || className != "IDC.Phase5.Fixture." + token || !Native.Title((nint)handle).EndsWith(token, StringComparison.Ordinal)) return 3;
                selections.Add(new(handle, pid, executable, className));
            }
            if (selections.Count != 2) return 3;
            var store = new ComposerStateStore(new(new(Guid.NewGuid(), "Crash fixture"), new CameraState(new(0, 0), 1), []));
            using var controller = new ComposerController(store);
            var journal = new AtomicFileRecoveryJournal(args[4]);
            await using var engine = new WindowManagementEngine(controller, store, platform, journal);
            await engine.InitializeAsync();
            var managed = await engine.ManageAsync(selections);
            if (managed.Count != 2 || managed.Any(m => m.Outcome != MotionOutcome.Applied)) throw new InvalidOperationException("Fixture manage failed.");
            var pan = Guid.NewGuid();
            controller.Dispatch(new BeginPan(pan, new(0, 0)));
            controller.Dispatch(new EndPan(pan, new(-200, -80)));
            await engine.DrainAsync();
            if (engine.Snapshot.Results.Any(m => m.Outcome != MotionOutcome.Applied)) throw new InvalidOperationException("Fixture engine move failed.");
            await File.WriteAllTextAsync(args[6], JsonSerializer.Serialize(new { ProcessId = Environment.ProcessId, ProcessStartUtcTicks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks }));
            await Task.Delay(Timeout.Infinite);
            return 0;
        }
        catch (Exception error) { await File.WriteAllTextAsync(args[6] + ".error", error.ToString()); return 4; }
    }
}
