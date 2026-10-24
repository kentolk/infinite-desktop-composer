using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace InfiniteDesktopComposer.WindowProbes;

internal static class Program
{
    private sealed record Step(string Name, string? Requested, string? Actual, string Outcome, int? NativeError, bool ForegroundChanged);
    private sealed record FixtureReport(string Kind, int ProcessId, string Original, bool Restored, IReadOnlyList<Step> Steps, string? Failure);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--fixture-server", StringComparer.Ordinal)) return FixtureServer.Run(args);
        if (args.Contains("--movement-crash-driver", StringComparer.Ordinal)) return MovementCrashDriver.Run(args).GetAwaiter().GetResult();
        if (!TryArguments(args, out var chromium, out var report)) return 2;
        var application = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Startup += async (_, _) =>
        {
            var results = new List<FixtureReport>();
            string? failure = null;
            try
            {
                var workspace = Path.GetDirectoryName(report)!;
                Directory.CreateDirectory(workspace);
                var token = Guid.NewGuid().ToString("N");
                using (var fixture = OwnedFixture.Win32(token)) results.Add(await Run(fixture));
                using (var fixture = OwnedFixture.Wpf(token)) results.Add(await Run(fixture));
                using (var fixture = await OwnedFixture.Chromium(chromium, workspace, token)) results.Add(await Run(fixture));
            }
            catch (Exception error) { failure = error.GetType().Name + ": " + error.Message; }
            var success = failure is null && results.Count == 3 && results.All(r => r.Restored && r.Failure is null && r.Steps.All(s => s.Outcome is "Exact" or "AdjustedByWindowOrOS" or "Observed" or "Restored"));
            try
            {
                await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
                {
                    Success = success, TimestampUtc = DateTimeOffset.UtcNow, NativeEnvelope = "full rectangle within -30000..30000",
                    IdentityGuard = "fixture-created HWND + PID + process start time + executable + unique token",
                    Failure = failure, Fixtures = results,
                    Policy = "Keep distant world geometry logical. Only verified bounded native slots may be considered later; no SW_HIDE or arbitrary huge native positions. Standard maximize may activate a test window; movement explicitly requests NOACTIVATE/NOZORDER."
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { success = false; }
            application.Shutdown(success ? 0 : 1);
        };
        return application.Run();
    }

    private static bool TryArguments(string[] args, out string chromium, out string report)
    {
        chromium = report = "";
        for (var i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length) return false;
            if (args[i] == "--chromium-path") chromium = Path.GetFullPath(args[++i]);
            else if (args[i] == "--report") report = Path.GetFullPath(args[++i]);
            else return false;
        }
        return File.Exists(chromium) && report.Length != 0;
    }

    private static async Task<FixtureReport> Run(OwnedFixture fixture)
    {
        fixture.EnsureIdentity();
        var original = Native.ReadRect(fixture.Handle);
        var saved = Native.Placement.Empty();
        if (!Native.GetWindowPlacement(fixture.Handle, ref saved)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var steps = new List<Step>();
        var restored = false;
        string? failure = null;
        try
        {
            await Move("Bounded move", original.Left + 180, original.Top + 100);
            var monitors = Native.Monitors();
            var right = monitors.Max(m => m.Right) + 80;
            var outside = new Native.Rect { Left = right, Top = monitors.Min(m => m.Top) + 80, Right = checked(right + original.Width), Bottom = checked(monitors.Min(m => m.Top) + 80 + original.Height) };
            if (InEnvelope(outside) && monitors.All(m => !outside.Intersects(m))) await Move("Nearby off-screen", outside.Left, outside.Top);
            else steps.Add(new("Nearby off-screen", outside.ToString(), null, "NoSafeSlot", null, false));
            await Move("Far positive bounded", 24000, 22000);
            await Move("Far negative bounded", -28000, -26000);
            await Restore("Return before maximize");
            fixture.EnsureIdentity();
            var maximize = saved; maximize.Flags |= 4; maximize.ShowCommand = 3;
            var foreground = Native.GetForegroundWindow();
            var accepted = Native.SetWindowPlacement(fixture.Handle, in maximize);
            var error = accepted ? (int?)null : Marshal.GetLastWin32Error();
            await Until(() => Native.IsZoomed(fixture.Handle), TimeSpan.FromSeconds(2));
            steps.Add(new("Maximize", "Maximized", Native.ReadRect(fixture.Handle).ToString(), accepted && Native.IsZoomed(fixture.Handle) ? "Observed" : "Failed", error, Native.GetForegroundWindow() != foreground));
        }
        catch (Exception error) { failure = error.GetType().Name + ": " + error.Message; }
        finally
        {
            try { restored = await Restore("Final restore"); }
            catch (Exception error) { failure = (failure is null ? "" : failure + "; ") + "Restore: " + error.Message; }
        }
        return new(fixture.Kind, fixture.ProcessId, original.ToString(), restored, steps.AsReadOnly(), failure);

        async Task Move(string name, int x, int y)
        {
            fixture.EnsureIdentity();
            var desired = new Native.Rect { Left = x, Top = y, Right = checked(x + original.Width), Bottom = checked(y + original.Height) };
            if (!InEnvelope(desired)) { steps.Add(new(name, desired.ToString(), null, "OutOfNativeRange", null, false)); return; }
            var foreground = Native.GetForegroundWindow();
            var accepted = Native.SetWindowPos(fixture.Handle, 0, x, y, original.Width, original.Height, Native.MoveFlags);
            var error = accepted ? (int?)null : Marshal.GetLastWin32Error();
            await Until(() => Native.ReadRect(fixture.Handle).Same(desired), TimeSpan.FromMilliseconds(900));
            fixture.EnsureIdentity();
            var actual = Native.ReadRect(fixture.Handle);
            steps.Add(new(name, desired.ToString(), actual.ToString(), !accepted ? "Rejected" : actual.Same(desired) ? "Exact" : "AdjustedByWindowOrOS", error, Native.GetForegroundWindow() != foreground));
        }

        async Task<bool> Restore(string name)
        {
            fixture.EnsureIdentity();
            var restore = saved; restore.Flags |= 4; // asynchronous placement, normal rect remains in workspace coordinates
            var foreground = Native.GetForegroundWindow();
            var accepted = Native.SetWindowPlacement(fixture.Handle, in restore);
            var error = accepted ? (int?)null : Marshal.GetLastWin32Error();
            await Until(() => Native.ReadRect(fixture.Handle).Same(original) && !Native.IsZoomed(fixture.Handle), TimeSpan.FromSeconds(2));
            fixture.EnsureIdentity();
            var actual = Native.ReadRect(fixture.Handle);
            var equal = accepted && actual.Same(original) && !Native.IsZoomed(fixture.Handle);
            steps.Add(new(name, original.ToString(), actual.ToString(), equal ? "Restored" : "RestoreMismatch", error, Native.GetForegroundWindow() != foreground));
            return equal;
        }
    }

    private static bool InEnvelope(Native.Rect rect) => rect.Width > 0 && rect.Height > 0 && rect.Left >= -30000 && rect.Top >= -30000 && rect.Right <= 30000 && rect.Bottom <= 30000;
    private static async Task Until(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < timeout) await Task.Delay(40);
    }
}
