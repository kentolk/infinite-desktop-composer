using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;
using InfiniteDesktopComposer.Infrastructure.Windows;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class LifecycleManagementNativeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LifetimeVerifierRejectsLiveMarkerLossAndConfirmsExitedOriginalProcess()
    {
        await using var server = await OwnedServer.Start();
        var platform = new WindowsWindowMotionPlatform(new(Environment.ProcessId));
        var capture = platform.Capture(server.Selection).Window!;
        var property = "InfiniteDesktopComposer.Identity." + capture.Identity.LifetimeId.ToString("N");
        try
        {
            Assert.False(IsClosed(platform, capture.Identity));
            MovementNativeMethods.RemovePropW((nint)capture.Identity.HandleValue, property);
            Assert.False(IsClosed(platform, capture.Identity));
            Assert.True(MovementNativeMethods.SetPropW((nint)capture.Identity.HandleValue, property, 1));
            var oldProcess = new NativeWindowIdentity(capture.Identity.LifetimeId, capture.Identity.HandleValue, capture.Identity.ProcessId,
                capture.Identity.ProcessCreationFileTimeUtc - 1, capture.Identity.ThreadId, capture.Identity.ExecutablePath, capture.Identity.ClassName);
            Assert.True(IsClosed(platform, oldProcess));
            await server.CloseAsync();
            Assert.True(IsClosed(platform, capture.Identity));
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
    }

    [Fact]
    public void LifetimeVerifierKeepsDestroyedHwndObligationWhileItsNonceSurvivesAnywhere()
    {
        using var first = new NativeWindowFixture();
        using var other = new NativeWindowFixture();
        using var process = Process.GetCurrentProcess();
        var thread = GetWindowThreadProcessId(first.Normal, out var pid);
        var identity = new NativeWindowIdentity(Guid.NewGuid(), first.Normal.ToInt64(), checked((int)pid),
            process.StartTime.ToUniversalTime().ToFileTimeUtc(), thread, Environment.ProcessPath!, first.ClassName);
        var property = "InfiniteDesktopComposer.Identity." + identity.LifetimeId.ToString("N");
        var platform = new WindowsWindowMotionPlatform(new(Environment.ProcessId));
        Assert.True(MovementNativeMethods.SetPropW(first.Normal, property, 1));
        Assert.True(MovementNativeMethods.SetPropW(other.Normal, property, 1));
        try
        {
            first.Dispose();
            Assert.False(IsClosed(platform, identity));
            MovementNativeMethods.RemovePropW(other.Normal, property);
            Assert.True(IsClosed(platform, identity));
        }
        finally { MovementNativeMethods.RemovePropW(other.Normal, property); }
    }

    private static bool IsClosed(WindowsWindowMotionPlatform platform, NativeWindowIdentity identity) => platform.IsLifetimeClosed(identity);

    [Fact]
    public async Task WinEventsSynchronizeOwnedExternalResizeAndShowStateWithoutSnapbackOrForcedRestore()
    {
        await using var f = await Fixture.Create();
        var original = f.Original;
        var journalBytes = await File.ReadAllBytesAsync(f.JournalPath, Token);
        var handle = (nint)original.Identity.HandleValue;
        var changed = new PixelRect(420, 240, 1020, 640);
        Position(handle, changed);
        await Until(() => f.Placement.Bounds.Position == new VirtualPoint(420, 240) && f.Placement.Bounds.Size == new VirtualSize(600, 400));
        Pan(f.Controller, 25); await f.Engine.DrainAsync(Token);
        Assert.Equal(Shift(changed, -25), f.Actual);
        var model = f.Placement;
        await Task.Delay(200, Token); await f.Engine.DrainAsync(Token);
        Assert.Equal(model, f.Placement); // Delayed self events cannot alter world geometry.

        foreach (var command in new[] { (Native: 6, State: SavedWindowState.Minimized), (Native: 3, State: SavedWindowState.Maximized) })
        {
            ShowWindow(handle, command.Native);
            await Until(() => f.Placement.State == command.State);
            var moves = f.Platform.MoveCalls;
            Pan(f.Controller, 100); await f.Engine.DrainAsync(Token);
            await Task.Delay(100, Token);
            Assert.Equal(command.State, f.Platform.Observe(original.Identity).Window!.State);
            Assert.Equal(moves, f.Platform.MoveCalls);
        }

        ShowWindow(handle, 4);
        await Until(() => f.Platform.Observe(original.Identity).Window?.State == SavedWindowState.Normal);
        var restored = new PixelRect(500, 300, 1120, 740);
        Position(handle, restored);
        await Until(() => f.Placement.State == SavedWindowState.Normal && f.Placement.Bounds.Position == new VirtualPoint(725, 300));
        Pan(f.Controller, 20); await f.Engine.DrainAsync(Token);
        Assert.Equal(Shift(restored, -20), f.Actual);
        Assert.Equal(journalBytes, await File.ReadAllBytesAsync(f.JournalPath, Token));
        Assert.Equal(original, Assert.Single((await f.Journal.ReadAsync(Token)).Document!.PendingEntries));
        Assert.Equal(MotionOutcome.Applied, Assert.Single(await f.Engine.RestoreAsync(false, Token)).Outcome);
        Assert.Equal(original.OriginalScreenBounds, f.ReadBounds(handle));
    }

    [Fact]
    public async Task DestroyedOwnedWindowLosesBindingAndNewProcessIsNeverAutomaticallyRebound()
    {
        await using var f = await Fixture.Create();
        var original = f.Original;
        await f.Server.CloseAsync();
        await Until(() => f.Engine.Snapshot.ManagedWindowIds.Count == 0 && f.Controller.Snapshot.Session.Windows.Count == 0
            && f.Engine.Snapshot.PendingRecoveryCount == 0);
        Assert.Empty((await f.Journal.ReadAsync(Token)).Document!.PendingEntries);
        await using var replacement = await OwnedServer.Start();
        var handle = (nint)replacement.Selection.HandleValue;
        var before = f.ReadBounds(handle);
        await Task.Delay(1200, Token); await f.Engine.DrainAsync(Token);
        var catalog = new WindowsWindowCatalog().Scan(new(Environment.ProcessId), Token);
        Assert.Contains(catalog.Windows, candidate => candidate.Facts.Handle == handle && candidate.Decision.IsCandidate);
        Assert.Empty(f.Engine.Snapshot.ManagedWindowIds);
        Assert.Empty(f.Controller.Snapshot.Session.Windows);
        Pan(f.Controller, 100); await f.Engine.DrainAsync(Token);
        Assert.Equal(before, f.ReadBounds(handle));
        Assert.Empty((await f.Journal.ReadAsync(Token)).Document!.PendingEntries);
    }

    [Fact]
    public async Task SyntheticDisconnectMovesRealOwnedWindowFreeAndReconnectRestoresRelativePinAndOriginalSize()
    {
        // Two logical test displays occupy the existing real primary work area. No actual display
        // is disabled or changed: every native motion targets our directly launched fixture only.
        var actualTopology = new WindowsWindowMotionPlatform(new(Environment.ProcessId)).ReadTopology();
        var area = actualTopology.Monitors.First(m => m.IsPrimary).WorkArea;
        Assert.True(area.Size.Width >= 1500 && area.Size.Height >= 700, "Native topology fixture requires a sufficiently large existing work area.");
        var x = checked((int)area.Left); var y = checked((int)area.Top);
        var half = checked((int)area.Size.Width / 2);
        var initial = new PixelRect(x + half + 120, y + 120, x + half + 640, y + 440);
        await using var f = await Fixture.Create(initial, TestTopology(x, y, half, true));
        var original = f.Original;
        var handle = (nint)original.Identity.HandleValue;
        var journalBytes = await File.ReadAllBytesAsync(f.JournalPath, Token);
        Assert.Equal(MotionOutcome.Applied, (await f.Engine.SetPinnedAsync(original.WindowId, true, Token)).Outcome);
        await f.Engine.DrainAsync(Token);
        Assert.Equal("native-test-B", f.Placement.PinState!.MonitorId);

        f.Platform.Topology = TestTopology(x, y, half, false);
        await Until(() => f.Placement.PinState is null && f.Engine.Snapshot.SuspendedPins.Any(pin => pin.WindowId == original.WindowId)
            && f.Actual.Left >= x && f.Actual.Right <= x + half);
        var free = f.Actual;
        Pan(f.Controller, 70); await f.Engine.DrainAsync(Token);
        Assert.Equal(Shift(free, -70), f.Actual);

        var freeChanged = new PixelRect(x + 100, y + 180, x + 700, y + 530);
        Position(handle, freeChanged);
        await Until(() => f.Placement.Bounds.Position == new VirtualPoint(x + 170, y + 180));
        f.Platform.Topology = TestTopology(x, y, half, true, half - 200);
        var returned = Shift(initial, -200);
        await Until(() => f.Placement.PinState?.MonitorId == "native-test-B" && f.Actual == returned);
        Assert.Equal(initial.Width, f.Actual.Width);
        Assert.Equal(initial.Height, f.Actual.Height);
        Assert.Empty(f.Engine.Snapshot.SuspendedPins);
        Pan(f.Controller, 90); await f.Engine.DrainAsync(Token);
        Assert.Equal(returned, f.Actual);
        Assert.Equal(journalBytes, await File.ReadAllBytesAsync(f.JournalPath, Token));
        Assert.Equal(original, Assert.Single((await f.Journal.ReadAsync(Token)).Document!.PendingEntries));
        Assert.Equal(MotionOutcome.Applied, Assert.Single(await f.Engine.RestoreAsync(false, Token)).Outcome);
        Assert.Equal(initial, f.ReadBounds(handle));
    }

    private static DesktopTopology TestTopology(int x, int y, int width, bool secondary, int? secondaryOffset = null)
    {
        var first = new ScreenRect(new(x, y), new(width, 700));
        var second = new ScreenRect(new(x + (secondaryOffset ?? width), y), new(width, 700));
        return new(new[] { new ProjectionMonitor("native-runtime-A", first, first, true, persistentId: "native-test-A") }
            .Concat(secondary ? [new ProjectionMonitor("native-runtime-B", second, second, persistentId: "native-test-B")] : []));
    }
    private static PixelRect Shift(PixelRect rect, int x) => new(rect.Left + x, rect.Top, rect.Right + x, rect.Bottom);
    private static void Position(nint handle, PixelRect rect) => Assert.True(SetWindowPos(handle, 0, rect.Left, rect.Top, checked((int)rect.Width), checked((int)rect.Height), 0x0014));
    private static void Pan(ComposerController controller, int distance)
    {
        var id = Guid.NewGuid();
        Assert.True(controller.Dispatch(new BeginPan(id, new(0, 0))).Applied);
        Assert.True(controller.Dispatch(new EndPan(id, new(-distance, 0))).Applied);
    }
    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(25, Token);
        Assert.True(condition(), "Owned lifecycle integration did not reach the expected state.");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required OwnedServer Server { get; init; }
        public required ComposerController Controller { get; init; }
        public required TopologyPlatform Platform { get; init; }
        public required WindowManagementEngine Engine { get; init; }
        public required AtomicFileRecoveryJournal Journal { get; init; }
        public required RecoveryEntry Original { get; init; }
        public required string JournalPath { get; init; }
        public WindowPlacement Placement => Assert.Single(Controller.Snapshot.Session.Windows);
        public PixelRect Actual => Platform.Observe(Original.Identity).Window!.ScreenBounds;
        public PixelRect ReadBounds(nint handle) => new WindowsWindowCatalog().Inspect(handle, new(Environment.ProcessId))!.Facts.Bounds!.Value;

        public static async Task<Fixture> Create(PixelRect? initial = null, DesktopTopology? topology = null)
        {
            var server = await OwnedServer.Start();
            var store = new ComposerStateStore(new(new(Guid.NewGuid(), "Lifecycle native fixture"), new CameraState(new(0, 0), 1), []));
            var controller = new ComposerController(store);
            var platform = new TopologyPlatform(new WindowsWindowMotionPlatform(new(Environment.ProcessId)), topology);
            var path = Path.Combine(server.Directory, "lifecycle-recovery.json");
            var journal = new AtomicFileRecoveryJournal(path);
            var source = new WindowsWindowEventSource();
            var engine = new WindowManagementEngine(controller, store, platform, journal, source);
            try
            {
                if (initial is { } rectangle) Position((nint)server.Selection.HandleValue, rectangle);
                await engine.InitializeAsync(Token);
                Assert.Equal(MotionOutcome.Applied, Assert.Single(await engine.ManageAsync([server.Selection], Token)).Outcome);
                await engine.DrainAsync(Token);
                var original = Assert.Single((await journal.ReadAsync(Token)).Document!.PendingEntries);
                Assert.Equal(server.Process.Id, original.Identity.ProcessId);
                Assert.Equal(server.StartTime.ToFileTimeUtc(), original.Identity.ProcessCreationFileTimeUtc);
                return new() { Server = server, Controller = controller, Platform = platform, Engine = engine,
                    Journal = journal, Original = original, JournalPath = path };
            }
            catch { await engine.DisposeAsync(); controller.Dispose(); await server.DisposeAsync(); throw; }
        }
        public async ValueTask DisposeAsync()
        {
            try { await Engine.DisposeAsync(); }
            finally { Controller.Dispose(); await Server.DisposeAsync(); }
        }
    }

    private sealed class TopologyPlatform(WindowsWindowMotionPlatform inner, DesktopTopology? initialTopology) : IWindowMotionPlatform, IWindowLifetimeVerifier
    {
        private DesktopTopology? topology = initialTopology;
        private int moveCalls;
        public int MoveCalls => Volatile.Read(ref moveCalls);
        public DesktopTopology? Topology { set => Volatile.Write(ref topology, value); }
        public CaptureResult Capture(WindowSelection selection) => inner.Capture(selection);
        public CaptureResult Observe(NativeWindowIdentity identity) => inner.Observe(identity);
        public DesktopTopology ReadTopology() => Volatile.Read(ref topology) ?? inner.ReadTopology();
        public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken)
        { Interlocked.Increment(ref moveCalls); return inner.MoveBatch(moves, cancellationToken); }
        public MotionResult Restore(RecoveryEntry entry, DesktopTopology current, bool startup) => inner.Restore(entry, current, startup);
        public void ReleaseIdentity(NativeWindowIdentity identity) => inner.ReleaseIdentity(identity);
        public bool IsLifetimeClosed(NativeWindowIdentity identity) => inner.IsLifetimeClosed(identity);
    }

    private sealed class OwnedServer : IAsyncDisposable
    {
        public required Process Process { get; init; }
        public required DateTime StartTime { get; init; }
        public required string Directory { get; init; }
        public required WindowSelection Selection { get; init; }
        private static string Executable
        {
            get
            {
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "InfiniteDesktopComposer.sln"))) directory = directory.Parent;
                return Path.Combine(directory!.FullName, "tools", "WindowProbes", "bin", "Release", "net8.0-windows", "WindowProbes.exe");
            }
        }
        public static async Task<OwnedServer> Start()
        {
            var token = Guid.NewGuid().ToString("N");
            var directory = Path.Combine(Path.GetTempPath(), "IDC-lifecycle-native-" + token);
            System.IO.Directory.CreateDirectory(directory);
            var readyFile = Path.Combine(directory, "ready.json");
            var startInfo = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var arg in new[] { "--fixture-server", "--ready-file", readyFile, "--token", token }) startInfo.ArgumentList.Add(arg);
            var process = System.Diagnostics.Process.Start(startInfo)!;
            var start = process.StartTime.ToUniversalTime();
            try
            {
                await Until(() => File.Exists(readyFile) || process.HasExited);
                using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(readyFile, Token));
                Assert.Equal(token, ready.RootElement.GetProperty("Token").GetString());
                Assert.Equal(process.Id, ready.RootElement.GetProperty("ProcessId").GetInt32());
                Assert.Equal(start.Ticks, ready.RootElement.GetProperty("ProcessStartUtcTicks").GetInt64());
                var window = ready.RootElement.GetProperty("Windows")[0];
                return new() { Process = process, StartTime = start, Directory = directory,
                    Selection = new(window.GetProperty("Handle").GetInt64(), process.Id, Executable, window.GetProperty("ClassName").GetString()!) };
            }
            catch
            {
                if (!process.HasExited && process.StartTime.ToUniversalTime() == start) { process.Kill(); await process.WaitForExitAsync(); }
                process.Dispose(); System.IO.Directory.Delete(directory, true); throw;
            }
        }
        public async Task CloseAsync()
        {
            if (Process.HasExited || Process.StartTime.ToUniversalTime() != StartTime) return;
            var handle = (nint)Selection.HandleValue;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == Process.Id) PostMessageW(handle, 0x0010, 0, 0);
            await Task.WhenAny(Process.WaitForExitAsync(), Task.Delay(3000));
            if (!Process.HasExited && Process.StartTime.ToUniversalTime() == StartTime)
            { Process.Kill(); await Process.WaitForExitAsync(); }
        }
        public async ValueTask DisposeAsync()
        {
            await CloseAsync(); Process.Dispose(); System.IO.Directory.Delete(Directory, true);
        }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
