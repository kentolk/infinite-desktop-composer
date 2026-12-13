using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private async Task<bool> RunDesktopZoomSmokeAsync(FixtureReady ready, Guid pinnedId, string imagePath)
    {
        _overviewWindow?.Close();
        var before = _controller.Snapshot;
        var sourceGeometry = ReadOwnedGeometry(ready);
        var monitor = ReadDesktopTopology().Monitors.OrderByDescending(value => value.IsPrimary).First();
        var pointer = new ScreenPoint(monitor.WorkArea.Left + 260, monitor.WorkArea.Top + 180);
        await OpenDesktopOverviewAsync(pointer, -120);
        await OverviewIdleAsync();
        if (_overviewWindow is not { IsVisible: true, IsDesktopNavigation: true } zoom || zoom.OverviewZoom >= 1)
            throw new InvalidOperationException("Desktop wheel did not open a fullscreen navigation overview below100%.");
        if (zoom.VisibleHandleCount != 0 || zoom.HasDraftChanges || !ReadOwnedGeometry(ready).SequenceEqual(sourceGeometry))
            throw new InvalidOperationException("Desktop zoom must not edit or move native windows.");
        SaveOverviewVisual(zoom, imagePath);
        zoom.PanDesktopBy(40, 20);
        zoom.CancelOverview();
        await OverviewIdleAsync();
        if (_controller.Snapshot.Session.Camera != before.Session.Camera || !ReadOwnedGeometry(ready).SequenceEqual(sourceGeometry))
            throw new InvalidOperationException("Esc committed desktop overview navigation.");

        var pin = await _management!.SetPinnedAsync(pinnedId, true, _lifetime.Token);
        if (pin.Outcome != Application.Management.MotionOutcome.Applied) throw new InvalidOperationException("Zoom smoke pin was rejected.");
        await _management.DrainAsync();
        var pinnedGeometry = ReadOwnedGeometry(ready);
        var pinnedIndex = before.Session.Windows.ToList().FindIndex(window => window.Id == pinnedId);
        await OpenDesktopOverviewAsync(pointer, -120);
        await OverviewIdleAsync();
        if (_overviewWindow is not { IsVisible: true, IsDesktopNavigation: true } returning)
            throw new InvalidOperationException("Desktop zoom did not reopen.");
        var pinnedPreview = returning.GetDesktopCardBounds(pinnedId);
        returning.PanDesktopBy(48, 24);
        returning.ApplyDesktopWheel(pointer, -120);
        if (returning.GetDesktopCardBounds(pinnedId) != pinnedPreview || returning.HasDraftChanges)
            throw new InvalidOperationException("Desktop overview changed a pinned card or draft.");
        returning.ApplyDesktopWheel(pointer, 1200);
        await _desktopNavigationTask;
        await _management.DrainAsync();
        await OverviewIdleAsync();
        var after = _controller.Snapshot;
        var navigatedGeometry = ReadOwnedGeometry(ready);
        if (_overviewWindow is not null || after.Mode != ComposerMode.Normal || after.Session.Camera.Fallback.Zoom != 1
            || after.Session.Camera.Fallback.Position == before.Session.Camera.Fallback.Position
            || !after.Session.Windows.Select(window => window.Bounds).SequenceEqual(before.Session.Windows.Select(window => window.Bounds))
            || navigatedGeometry[pinnedIndex] != pinnedGeometry[pinnedIndex]
            || navigatedGeometry.Zip(pinnedGeometry).Any(pair => pair.First.Width != pair.Second.Width || pair.First.Height != pair.Second.Height))
            throw new InvalidOperationException("Desktop100% return did not preserve native size/pin and commit camera-only navigation.");
        await _management.SetPinnedAsync(pinnedId, false, _lifetime.Token);
        return true;
    }
}
