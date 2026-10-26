using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Restoration;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Restoration;

namespace InfiniteDesktopComposer.Windows.Tests;

[Collection("Global input")]
public sealed class WindowsLaunchTests
{
    private static WindowPlacement Placement(LaunchProfile? profile = null, bool auto = true, WindowMatchRule? rule = null)
        => new(Guid.NewGuid(), Guid.NewGuid(), rule ?? new("fixture"), new(new(0, 0), new(300, 200)), autoLaunch: auto, launchProfile: profile);
    private static LaunchProfile Enabled(string? path = null, string? directory = null, IEnumerable<string>? arguments = null)
        => new(Guid.NewGuid(), path ?? MovementTests.Server.Executable, arguments, directory, true);
    private static RuntimeWindow Window() => new(Guid.NewGuid(), 123, 42, "fixture");
    private static LaunchPolicy Policy(int attempts = 2, int timeout = 200) => new(attempts, TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(timeout));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MissingDisabledAndAutoLaunchOffAreDeniedWithoutDiscoveryOrStart(int kind)
    {
        var source = new ScriptedSource(_ => []); var starts = 0;
        var profile = kind == 0 ? null : kind == 1 ? new LaunchProfile(Guid.NewGuid(), MovementTests.Server.Executable) : Enabled();
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return null; });
        var result = await launcher.LaunchAsync(Placement(profile, kind != 2), Policy(), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.Denied, result.Status); Assert.Equal(0, result.Attempts);
        Assert.Equal(0, starts); Assert.Equal(0, source.Reads);
    }

    [Theory]
    [InlineData("relative.exe")]
    [InlineData("https://example.invalid/app.exe")]
    [InlineData("C:\\IDC-missing-app-9F3A.exe")]
    public async Task InvalidExecutableIsDeniedBeforeStart(string path)
    {
        var starts = 0;
        var launcher = new WindowsApplicationLaunchService(new ScriptedSource(_ => []), new WindowMatchingService(), _ => { starts++; return null; });
        var result = await launcher.LaunchAsync(Placement(Enabled(path)), Policy(), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.Denied, result.Status); Assert.Equal(0, result.Attempts); Assert.Equal(0, starts);
    }

    [Fact]
    public async Task InvalidWorkingDirectoryAndExistingNonExecutableAreDenied()
    {
        using var directory = new OwnedDirectory();
        var text = Path.Combine(directory.Path, "not-an-app.txt"); await File.WriteAllTextAsync(text, "fixture", TestContext.Current.CancellationToken);
        foreach (var profile in new[] { Enabled(directory: Path.Combine(directory.Path, "missing")), Enabled(text) })
        {
            var launcher = new WindowsApplicationLaunchService(new ScriptedSource(_ => []), new WindowMatchingService(), _ => throw new InvalidOperationException("Start must not run."));
            var result = await launcher.LaunchAsync(Placement(profile), Policy(), TestContext.Current.CancellationToken);
            Assert.Equal(LaunchStatus.Denied, result.Status); Assert.Equal(0, result.Attempts);
        }
    }

    [Fact]
    public void ArgumentTokensStayLiteralAndWorkingDirectoryDoesNotResolveExecutable()
    {
        var args = new[] { "with space", "", "\"quoted\"", "& echo literal", "--value=a b" };
        var profile = Enabled(directory: Path.GetTempPath(), arguments: args);
        var start = WindowsApplicationLaunchService.CreateStartInfo(profile);
        Assert.False(start.UseShellExecute); Assert.Equal("", start.Verb);
        Assert.Equal(Path.GetFullPath(MovementTests.Server.Executable), start.FileName);
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()), start.WorkingDirectory);
        Assert.Equal(args, start.ArgumentList); Assert.Equal("", start.Arguments);
    }

    [Fact]
    public async Task FailedStartsConsumePolicyCountAndRefreshBeforeEveryRetry()
    {
        var starts = 0; var source = new ScriptedSource(_ => []);
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; throw new Win32Exception(2); });
        var result = await launcher.LaunchAsync(Placement(Enabled()), Policy(3, 500), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.Failed, result.Status); Assert.Equal(3, result.Attempts);
        Assert.Equal(3, starts); Assert.Equal(3, source.Reads);
    }

    [Fact]
    public async Task SuccessfulStartWithoutWindowTimesOutWithoutStartingAnotherCopy()
    {
        var starts = 0; var source = new ScriptedSource(_ => []);
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return Process.GetCurrentProcess(); });
        var watch = Stopwatch.StartNew();
        var result = await launcher.LaunchAsync(Placement(Enabled()), Policy(5, 80), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.TimedOut, result.Status); Assert.Equal(1, result.Attempts);
        Assert.Equal(1, starts); Assert.InRange(watch.ElapsedMilliseconds, 50, 2000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingOrAmbiguousWindowRaceNeverStartsAProcess(bool ambiguous)
    {
        var window = Window(); var starts = 0;
        var source = new ScriptedSource(_ => ambiguous ? [window, Window()] : [window]);
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return null; });
        var result = await launcher.LaunchAsync(Placement(Enabled()), Policy(), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.Denied, result.Status); Assert.Equal(0, result.Attempts); Assert.Equal(0, starts);
    }

    [Fact]
    public async Task NewAmbiguityAfterStartStopsPollingWithoutAnotherProcess()
    {
        var starts = 0; var source = new ScriptedSource(read => read == 1 ? [] : [Window(), Window()]);
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return Process.GetCurrentProcess(); });
        var result = await launcher.LaunchAsync(Placement(Enabled()), Policy(5), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.Failed, result.Status); Assert.Equal(1, result.Attempts); Assert.Equal(1, starts);
    }

    [Fact]
    public async Task WindowAppearingAfterFailedStartWinsBeforeRetry()
    {
        var window = Window(); var starts = 0; var source = new ScriptedSource(read => read == 1 ? [] : [window]);
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; throw new Win32Exception(2); });
        var result = await launcher.LaunchAsync(Placement(Enabled()), Policy(), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.WindowReady, result.Status); Assert.Equal(window.RuntimeId, result.RuntimeWindowId);
        Assert.Equal(1, result.Attempts); Assert.Equal(1, starts);
    }

    [Fact]
    public async Task InconclusiveMetadataNeverLaunches()
    {
        var starts = 0; var source = new ScriptedSource(_ => [new(Guid.NewGuid(), 123, 42, "fixture", windowClass: "same")]);
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return null; });
        var result = await launcher.LaunchAsync(Placement(Enabled(), rule: new("fixture", @"C:\fixture.exe", "same")), Policy(), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.Denied, result.Status); Assert.Equal(0, starts);
    }

    [Fact]
    public async Task CancellationBeforeLaunchHasNoEffectsAndHangingDiscoveryHonorsOverallDeadline()
    {
        var starts = 0; var source = new HangingSource();
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), _ => { starts++; return null; });
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => launcher.LaunchAsync(Placement(Enabled()), Policy(), cancelled.Token));
        var result = await launcher.LaunchAsync(Placement(Enabled()), Policy(timeout: 50), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.TimedOut, result.Status); Assert.Equal(0, result.Attempts); Assert.Equal(0, starts);
    }

    [Fact]
    public async Task ControlledOwnedFixtureLaunchFindsUniqueWindowWithLiteralSpacedPath()
    {
        await using var owned = new OwnedLaunch(); await using var source = new WindowsRuntimeWindowSource();
        var launcher = new WindowsApplicationLaunchService(source, new WindowMatchingService(), owned.Start);
        var result = await launcher.LaunchAsync(owned.Placement, Policy(3, 8000), TestContext.Current.CancellationToken);
        Assert.Equal(LaunchStatus.WindowReady, result.Status); Assert.Equal(1, result.Attempts);
        var snapshot = await source.ReadAsync(TestContext.Current.CancellationToken);
        var match = new WindowMatchingService().Match(owned.Placement.MatchRule, snapshot);
        Assert.Equal(WindowMatchStatus.Unique, match.Status); Assert.Equal(result.RuntimeWindowId, match.UniqueWindowId);
        Assert.Single(owned.Started);
        await owned.VerifyReady();
    }

    [Fact]
    public async Task CancellationAfterOwnedProcessStartsLeavesItRunning()
    {
        await using var owned = new OwnedLaunch();
        var launcher = new WindowsApplicationLaunchService(new ScriptedSource(_ => []), new WindowMatchingService(), owned.Start);
        using var cancellation = new CancellationTokenSource();
        var launching = launcher.LaunchAsync(owned.Placement, Policy(3, 10000), cancellation.Token);
        await owned.VerifyReady(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => launching);
        Assert.Single(owned.Started); Assert.False(owned.Started[0].Process.HasExited);
    }

    [Fact]
    public async Task DiscoveryCannotTrustLifetimesAfterItsNativeWatcherStops()
    {
        await using var source = new WindowsRuntimeWindowSource(new EmptyCatalog());
        await source.ReadAsync(TestContext.Current.CancellationToken);
        await source.StopLifetimeWatchingAsync();
        await Assert.ThrowsAsync<WindowMatchIndeterminateException>(() => source.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RuntimeDiscoveryKeepsTokensAcrossMovesAndRevokesLifetimeEventsWithoutTouchingNonce()
    {
        await using var server = await MovementTests.Server.Start();
        await using var source = new WindowsRuntimeWindowSource();
        var first = await source.ReadAsync(TestContext.Current.CancellationToken);
        var target = Assert.Single(first, w => w.Handle == server.Selections[0].HandleValue);
        var second = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(target.RuntimeId, Assert.Single(second, w => w.Handle == target.Handle).RuntimeId);
        var platform = new WindowsWindowMotionPlatform(new(Environment.ProcessId));
        var capture = platform.Capture(server.Selections[0]).Window!;
        try
        {
            var moved = new PixelRect(300, 300, 820, 620);
            Assert.Equal(MotionOutcome.Applied, Assert.Single(platform.MoveBatch([new(Guid.NewGuid(), capture.Identity, moved)], CancellationToken.None)).Outcome);
            var afterMove = await source.ReadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(target.RuntimeId, Assert.Single(afterMove, w => w.Handle == target.Handle).RuntimeId);
            source.InvalidateWindowLifetime(target.Handle);
            var afterDestroySignal = await source.ReadAsync(TestContext.Current.CancellationToken);
            Assert.NotEqual(target.RuntimeId, Assert.Single(afterDestroySignal, w => w.Handle == target.Handle).RuntimeId);
            await source.DisposeAsync();
            Assert.Equal(MotionOutcome.Applied, platform.Observe(capture.Identity).Outcome);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => source.ReadAsync(TestContext.Current.CancellationToken));
        }
        finally { platform.ReleaseIdentity(capture.Identity); }
    }

    private sealed class ScriptedSource(Func<int, IReadOnlyList<RuntimeWindow>> read) : IRuntimeWindowSource
    {
        public int Reads;
        public Task<IReadOnlyList<RuntimeWindow>> ReadAsync(CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(read(++Reads)); }
    }
    private sealed class EmptyCatalog : IWindowCatalog
    {
        public WindowScanResult Scan(DiagnosticOptions options, CancellationToken cancellationToken = default) => new([], [], []);
    }
    private sealed class HangingSource : IRuntimeWindowSource
    {
        public Task<IReadOnlyList<RuntimeWindow>> ReadAsync(CancellationToken cancellationToken)
            => new TaskCompletionSource<IReadOnlyList<RuntimeWindow>>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
    }
    private sealed class OwnedDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "IDC-launch-" + Guid.NewGuid().ToString("N"));
        public OwnedDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            var expectedParent = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()).TrimEnd('\\');
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) == expectedParent && System.IO.Path.GetFileName(Path).StartsWith("IDC-launch-", StringComparison.Ordinal)) Directory.Delete(Path, true);
        }
    }
    private sealed class OwnedLaunch : IAsyncDisposable
    {
        private readonly OwnedDirectory directory = new();
        private readonly string token = Guid.NewGuid().ToString("N");
        public List<(Process Process, DateTime StartUtc)> Started { get; } = [];
        private string ReadyPath => Path.Combine(directory.Path, "path with spaces", "ready.json");
        public WindowPlacement Placement => WindowsLaunchTests.Placement(Enabled(arguments: ["--fixture-server", "--ready-file", ReadyPath, "--token", token]),
            rule: new("WindowProbes", MovementTests.Server.Executable, "IDC.Phase5.Fixture." + token, "^IDC Phase5 Fixture 1 " + token + "$"));
        public Process? Start(ProcessStartInfo info)
        {
            var started = Process.Start(info)!;
            Started.Add((Process.GetProcessById(started.Id), started.StartTime.ToUniversalTime()));
            return started;
        }
        public async Task VerifyReady()
        {
            await MovementTests.Server.Until(() => File.Exists(ReadyPath) || Started.Any(item => item.Process.HasExited));
            Assert.True(File.Exists(ReadyPath));
            using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(ReadyPath, TestContext.Current.CancellationToken));
            var item = Assert.Single(Started);
            Assert.Equal(token, ready.RootElement.GetProperty("Token").GetString());
            Assert.Equal(item.Process.Id, ready.RootElement.GetProperty("ProcessId").GetInt32());
            Assert.Equal(item.StartUtc.Ticks, ready.RootElement.GetProperty("ProcessStartUtcTicks").GetInt64());
        }
        public async ValueTask DisposeAsync()
        {
            foreach (var item in Started)
            {
                if (!item.Process.HasExited && item.Process.StartTime.ToUniversalTime() == item.StartUtc) { item.Process.Kill(); await item.Process.WaitForExitAsync(); }
                item.Process.Dispose();
            }
            directory.Dispose();
        }
    }
}
