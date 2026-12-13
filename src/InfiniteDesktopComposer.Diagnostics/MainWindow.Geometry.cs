using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;
using System.Windows.Media;
using CoordinateDpi = InfiniteDesktopComposer.Domain.Coordinates.DpiScale;
namespace InfiniteDesktopComposer.Diagnostics;
public partial class MainWindow
{
    private GeometrySmokeEvidence? _geometrySmoke;
    private DesktopTopology LiveTopology() => new((_lastResult?.Monitors ?? []).Select(m => new ProjectionMonitor(m.DeviceName, Rect(m.Bounds), Rect(m.WorkArea), m.IsPrimary,
        m.EffectiveDpiX is { } x && m.EffectiveDpiY is { } y ? new CoordinateDpi(x, y) : null, m.PersistentDeviceId)));
    private static ScreenRect Rect(InfiniteDesktopComposer.Application.Diagnostics.PixelRect r) => new(new ScreenPoint(r.Left, r.Top), new ScreenSize((double)r.Right - r.Left, (double)r.Bottom - r.Top));
    private static WindowPlacement Fixture(double x, double y) => new(Guid.NewGuid(), Guid.NewGuid(), new WindowMatchRule("calculated-fixture"), new VirtualRect(new VirtualPoint(x, y), new VirtualSize(100, 80)));
    private void RenderGeometry(CameraState camera)
    {
        if (_lastResult is null) return;
        try
        {
            var topology = LiveTopology();
            var ok = topology.TryGetVisibleWorldRegions(camera, out var regions);
            var projection = WindowProjector.Project(Fixture(40, 40), camera, topology);
            GeometryText.Text = $"Расчётный пример (40,40; 100×80): {projection.Status} · областей мира: {(ok ? regions!.Count.ToString() : "ошибка")} · сохранённых окон: {_store.Snapshot.Session.Windows.Count}";
        }
        catch (ArgumentException) { GeometryText.Text = "Геометрия снимка недоступна; окна не перемещаются."; }
    }
    private async Task RunGeometrySmokeAsync()
    {
        try
        {
            var topology = new DesktopTopology([
                new ProjectionMonitor("fixture-left", new ScreenRect(new ScreenPoint(-1000,0), new ScreenSize(800,800)), new ScreenRect(new ScreenPoint(-1000,0), new ScreenSize(800,760)), dpi: new CoordinateDpi(144,144), persistentId: "fixture-persistent"),
                new ProjectionMonitor("fixture-right", new ScreenRect(new ScreenPoint(0,0), new ScreenSize(1200,800)), new ScreenRect(new ScreenPoint(0,0), new ScreenSize(1200,760)), dpi: new CoordinateDpi(96,96))]);
            var placement = Fixture(40, 40);
            var original = placement.Bounds;
            var before = WindowProjector.Project(placement, _store.Snapshot.Session.Camera.Fallback, topology);
            var gesture = Guid.NewGuid();
            await ObserveCommandAsync(new BeginPan(gesture, new ScreenPoint(0, 0)), s => s.Mode == ComposerMode.Panning, "geometry-begin", null);
            await ObserveCommandAsync(new MovePan(gesture, new ScreenPoint(200, 0)), s => s.Session.Camera.Fallback.Position.X == -200, "geometry-move", null);
            await ObserveCommandAsync(new EndPan(gesture, new ScreenPoint(200, 0)), s => s.Mode == ComposerMode.Normal && s.Session.Camera.Fallback.Position.X == -200, "geometry-end", null);
            var camera = _store.Snapshot.Session.Camera.Fallback;
            var after = WindowProjector.Project(placement, camera, topology);
            var pinOk = WindowPinningGeometry.TryPin(placement, camera, "fixture-persistent", out var pinned);
            var movedCamera = new CameraState(new VirtualPoint(500, 25), 2);
            var pinnedProjection = WindowProjector.Project(pinned!, movedCamera, topology);
            var unpinOk = WindowPinningGeometry.TryUnpin(pinned!, movedCamera, out var unpinned);
            var unpinnedProjection = WindowProjector.Project(unpinned!, movedCamera, topology);
            var huge = WindowProjector.Project(Fixture(1e100, 1e100), new CameraState(new VirtualPoint(1e100, 1e100), 2), topology);
            var gap = WindowProjector.Project(Fixture(-150, 40), new CameraState(new VirtualPoint(0, 0), 1), topology);
            var regionsOk = topology.TryGetVisibleWorldRegions(camera, out var regions);
            var visualDpi = VisualTreeHelper.GetDpi(this);
            var dpi = new CoordinateDpi(visualDpi.PixelsPerInchX, visualDpi.PixelsPerInchY);
            var origin = new ScreenPoint(-1234, 567);
            var px = new ScreenPoint(origin.X + 200 * visualDpi.DpiScaleX, origin.Y + 80 * visualDpi.DpiScaleY);
            var dipOk = DpiTransform.TryToDip(px, origin, dpi, out var dip) && DpiTransform.TryToPixels(dip!, origin, dpi, out var roundtrip) && Math.Abs(roundtrip!.X - px.X) < 1e-8 && Math.Abs(dip!.X - 200) < 1e-8 && Math.Abs(dip.Y - 80) < 1e-8;
            var fixtureDpiOk = DpiTransform.TryToDip(new ScreenPoint(-700, 150), new ScreenPoint(-1000, 0), new CoordinateDpi(144, 144), out var fixtureDip) && fixtureDip!.X == 200 && fixtureDip.Y == 100;
            var exactNative = after.NativeBounds is { Left: 240, Top: 40, Right: 340, Bottom: 120 } && huge.NativeBounds is { Left: 0, Top: 0, Right: 100, Bottom: 80 };
            var liveDpi = _lastResult!.Monitors.All(m => m.EffectiveDpiX > 0 && m.EffectiveDpiY > 0);
            var displacement = after.Bounds!.Left - before.Bounds!.Left;
            var pinPreserved = pinnedProjection.Bounds == after.Bounds && unpinnedProjection.Bounds == pinnedProjection.Bounds;
            var passed = fixtureDpiOk && exactNative && displacement == 200 && placement.Bounds == original && pinOk && unpinOk && pinPreserved && huge.NativeBounds is not null && gap.Status == WindowProjectionStatus.Offscreen && gap.NativeBounds is null && regionsOk && regions!.Count == 2 && dipOk && liveDpi && !_input.IsRunning && _store.Snapshot.Session.Windows.Count == 0;
            _geometrySmoke = new(passed, displacement, pinPreserved, huge.NativeBounds is not null, gap.NativeBounds is null, regions!.Count, dipOk, visualDpi.PixelsPerInchX, visualDpi.PixelsPerInchY, dip!.X, dip.Y, liveDpi, null, fixtureDpiOk, exactNative);
        }
        catch (Exception exception) { _geometrySmoke = new(false, 0, false, false, false, 0, false, 0, 0, 0, 0, false, exception.GetType().Name); }
        InputStatusText.Text = $"Geometry smoke: {(_geometrySmoke.Passed ? "PASS" : "FAIL")} · ввод выключен";
    }
}
internal sealed record GeometrySmokeEvidence(bool Passed, double DragPixels, bool PinUnpinPreservedScreen, bool HugeCancellationVisible, bool GapHasNoNativeBounds, int VisibleWorldRegions, bool LocalWpfRoundtrip, double WpfDpiX, double WpfDpiY, double LocalDipX, double LocalDipY, bool LiveMonitorDpiAvailable, string? ErrorType, bool FixtureMixedDpiConversion = false, bool ExactNativeRectangles = false)
{
    public string FixtureTopology => "synthetic negative/gapped 144/96 DPI; not a hardware claim";
}
