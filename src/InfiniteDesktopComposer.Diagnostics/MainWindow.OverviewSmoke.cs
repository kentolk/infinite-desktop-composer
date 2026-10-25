using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Overview;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private OverviewSmokeEvidence? _overviewSmoke;

    private async Task RunOverviewSmokeAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "IDC-overview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var readyPath = Path.Combine(directory, "ready.json");
        var journal = Path.Combine(directory, "recovery-v1.json");
        var token = Guid.NewGuid().ToString("N");
        var previewBaseline = WindowsDwmThumbnail.ActiveRegistrationCount;
        var screenshot = Path.Combine(Path.GetDirectoryName(_options.ScreenshotPath!)!, Path.GetFileNameWithoutExtension(_options.ScreenshotPath!) + "-overview.png");
        Process? child = null; long startTicks = 0;
        var cancelIsolated = false; var appliedNative = false; var fallbackReadable = false; var staleRefused = false;
        var closedRefused = false; var journalUnchanged = false; var previewsReleased = false;
        var livePreviews = 0; var handles = 0; string? error = null;
        var outcomes = new List<string>();
        try
        {
            if (_input.IsRunning) throw new InvalidOperationException("Overview smoke must not install input hooks.");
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
            await InitializeManagementAsync(journal);
            if (_management?.Snapshot.State != ManagementState.Ready) throw new InvalidOperationException("Isolated engine not ready.");
            var enroll = await _management.ManageAsync(fixture.Windows.Select(window => new WindowSelection(window.Handle, child.Id, child.MainModule!.FileName, window.ClassName)).ToArray());
            if (enroll.Count != 2 || enroll.Any(result => result.Outcome != MotionOutcome.Applied)) throw new InvalidOperationException("Owned windows not enrolled.");
            var firstId = enroll[0].WindowId;
            var initial = _controller.Snapshot;
            var placements = initial.Session.Windows.Select(window => window.Id == firstId
                ? window.Move(new(new(1000, 500), window.Bounds.Size)) : window).ToArray();
            if (!_controller.Dispatch(new ReplaceManagedWindows(initial.Version, initial.Session.Workspace.Id, placements)).Applied)
                throw new InvalidOperationException("Fixture setup admission failed.");
            await _management.DrainAsync();
            var journalBefore = await File.ReadAllBytesAsync(journal);
            var validator = new WindowsWindowMotionPlatform(new(Environment.ProcessId));

            var opened = await _management.BeginOverviewAsync();
            if (!opened.Applied) throw new InvalidOperationException("Overview did not open: " + opened.Message);
            var identity = opened.Sources.Single(source => source.WindowId == firstId).Identity;
            var originalNative = validator.Observe(identity).Window?.ScreenBounds ?? throw new InvalidOperationException("Fixture geometry unavailable.");
            var sourceBounds = _controller.Snapshot.Session.Windows.Single(window => window.Id == firstId).Bounds;
            if (sourceBounds.Position != new VirtualPoint(1000, 500)) throw new InvalidOperationException("Required source coordinates missing.");
            var editor = ShowOverview(opened, forceFallback: true);
            await OverviewIdleAsync();
            editor.SelectCard(firstId);
            if (!editor.EditCard(firstId, 500, 300, OverviewResizeEdges.None, false)) throw new InvalidOperationException("Card move rejected.");
            editor.FitView();
            await OverviewIdleAsync();
            var edited = _controller.Snapshot.Draft!.Layout.Windows.Single(window => window.Id == firstId).Bounds;
            handles = editor.VisibleHandleCount;
            fallbackReadable = editor.FallbackCardCount == 2 && editor.CardCount == 2 && handles == 8;
            cancelIsolated = edited.Position == new VirtualPoint(1500, 800)
                && _controller.Snapshot.Session.Windows.Single(window => window.Id == firstId).Bounds == sourceBounds
                && validator.Observe(identity).Window?.ScreenBounds == originalNative;
            SaveOverviewVisual(editor, screenshot);
            editor.CancelOverview();
            await OverviewIdleAsync();
            cancelIsolated &= _controller.Snapshot.Mode == ComposerMode.Normal && _controller.Snapshot.Draft is null
                && _controller.Snapshot.Session.Windows.Single(window => window.Id == firstId).Bounds == sourceBounds
                && validator.Observe(identity).Window?.ScreenBounds == originalNative
                && WindowsDwmThumbnail.ActiveRegistrationCount == previewBaseline;
            if (!cancelIsolated || !fallbackReadable) throw new InvalidOperationException("Cancel isolation, fallback or eight-handle evidence failed.");

            opened = await _management.BeginOverviewAsync();
            if (!opened.Applied) throw new InvalidOperationException("Second Overview did not open.");
            editor = ShowOverview(opened);
            await OverviewIdleAsync();
            livePreviews = editor.LiveThumbnailCount;
            editor.SelectCard(firstId);
            if (!editor.EditCard(firstId, 100, 80, OverviewResizeEdges.None, false)
                || !editor.EditCard(firstId, 80, 40, OverviewResizeEdges.Right | OverviewResizeEdges.Bottom, false))
                throw new InvalidOperationException("Move/resize edit rejected.");
            var apply = await editor.ApplyAsync();
            outcomes.AddRange(apply.Select(result => "apply:" + result.Outcome));
            await _management.DrainAsync(); await OverviewIdleAsync();
            var actual = validator.Observe(identity).Window?.ScreenBounds;
            var expected = new PixelRect(originalNative.Left + 100, originalNative.Top + 80, originalNative.Right + 180, originalNative.Bottom + 120);
            appliedNative = apply.Any(result => result.WindowId == firstId && result.Outcome == MotionOutcome.Applied) && actual == expected;
            journalUnchanged = journalBefore.SequenceEqual(await File.ReadAllBytesAsync(journal));
            if (!appliedNative || !journalUnchanged) throw new InvalidOperationException("Actual move/resize or recovery before-image failed.");

            opened = await _management.BeginOverviewAsync();
            if (!opened.Applied) throw new InvalidOperationException("Conflict Overview did not open.");
            editor = ShowOverview(opened);
            await OverviewIdleAsync();
            if (!editor.EditCard(firstId, 40, 20, OverviewResizeEdges.None, false)) throw new InvalidOperationException("Conflict edit rejected.");
            var externalTarget = new PixelRect(expected.Left + 13, expected.Top + 7, expected.Right + 13, expected.Bottom + 7);
            var external = validator.MoveBatch([new(firstId, identity, externalTarget, expected)], CancellationToken.None);
            if (external.Count != 1 || external[0].Outcome != MotionOutcome.Applied) throw new InvalidOperationException("Owned external-change setup failed.");
            var conflict = await editor.ApplyAsync();
            outcomes.AddRange(conflict.Select(result => "external:" + result.Outcome));
            await _management.DrainAsync(); await OverviewIdleAsync();
            staleRefused = conflict.Any(result => result.WindowId == firstId && result.Outcome == MotionOutcome.Conflict)
                && validator.Observe(identity).Window?.ScreenBounds == externalTarget;
            if (!staleRefused) throw new InvalidOperationException("External geometry was not preserved/refused.");

            opened = await _management.BeginOverviewAsync();
            if (!opened.Applied) throw new InvalidOperationException("Closed-source Overview did not open.");
            editor = ShowOverview(opened);
            await OverviewIdleAsync();
            if (!editor.EditCard(firstId, 40, 20, OverviewResizeEdges.None, false)) throw new InvalidOperationException("Closed-source edit rejected.");
            if (child.HasExited || child.StartTime.ToUniversalTime().Ticks != startTicks) throw new InvalidOperationException("Owned fixture lifetime changed.");
            child.Kill(); await child.WaitForExitAsync();
            var unavailable = await editor.ApplyAsync();
            outcomes.AddRange(unavailable.Select(result => "closed:" + result.Outcome));
            await OverviewIdleAsync();
            closedRefused = unavailable.Any(result => result.WindowId == firstId && result.Outcome is MotionOutcome.NotFound or MotionOutcome.IdentityMismatch)
                && unavailable.All(result => result.WindowId != firstId || result.Outcome != MotionOutcome.Applied);
            previewsReleased = WindowsDwmThumbnail.ActiveRegistrationCount == previewBaseline;
            if (!closedRefused || !previewsReleased) throw new InvalidOperationException("Closed source or preview cleanup evidence failed.");
        }
        catch (Exception exception) { error = exception.GetType().Name + ": " + exception.Message; }
        finally
        {
            CloseOverview();
            await OverviewIdleAsync();
            await CloseManagementAsync();
            _management = null;
            previewsReleased &= WindowsDwmThumbnail.ActiveRegistrationCount == previewBaseline;
            if (child is not null)
            {
                try { if (!child.HasExited && child.StartTime.ToUniversalTime().Ticks == startTicks) { child.Kill(); await child.WaitForExitAsync(); } }
                finally { child.Dispose(); }
            }
        }
        var passed = error is null && cancelIsolated && appliedNative && fallbackReadable && staleRefused && closedRefused
            && journalUnchanged && previewsReleased && !_managementCleanupFailed && !_input.IsRunning;
        _overviewSmoke = new(passed, cancelIsolated, appliedNative, fallbackReadable, staleRefused, closedRefused, journalUnchanged,
            previewsReleased, previewBaseline, WindowsDwmThumbnail.ActiveRegistrationCount, livePreviews, handles, screenshot, outcomes, error);
        ManagementStatusText.Text = passed ? "Overview smoke: PASS · черновик, Esc, apply, конфликты и ресурсы" : "Overview smoke: FAIL · " + error;
    }

    private Task OverviewIdleAsync() => Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task;
    private static void SaveOverviewVisual(OverviewWindow editor, string path)
    {
        editor.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(editor);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(editor.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(editor.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(editor);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        EnsureParentDirectory(path);
        using var stream = File.Create(path); png.Save(stream);
    }
}

internal sealed record OverviewSmokeEvidence(bool Passed, bool CancelSourceAndNativeUnchanged, bool AppliedActualMoveAndResize,
    bool ForcedFallbackReadable, bool ExternalGeometryConflictRefused, bool ClosedSourceRefused, bool RecoveryBeforeImageBytesUnchanged,
    bool PreviewRegistrationsReleased, int InitialRegistrationCount, int FinalRegistrationCount, int ObservedLivePreviewCount,
    int SelectedResizeHandleCount, string EditorScreenshotPath, IReadOnlyList<string> Outcomes, string? Error)
{
    public bool ArbitraryUserWindowsMoved => false;
    public bool WpfLayoutScreenshotOnly => true;
    public bool LiveDwmOutputCaptured => false;
}
