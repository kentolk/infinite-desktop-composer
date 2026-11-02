using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Diagnostics;

internal sealed record DesktopOverviewOptions(PixelRect Bounds, CameraState SourceCamera, ScreenPoint Pointer, int WheelDelta);

public partial class OverviewWindow
{
    private readonly DesktopOverviewOptions? desktop;
    private readonly DesktopOverviewNavigation? desktopNavigation;
    private HwndSource? desktopSource;
    private DesktopPan? desktopPan;
    private bool desktopPlacement, desktopPlacementReady, desktopCloseQueued;

    internal bool IsDesktopNavigation => desktop is not null;
    internal event EventHandler<CameraState>? DesktopViewAccepted;
    internal CameraState DesktopView => view;
    internal ScreenRect? GetDesktopCardBounds(Guid id) => cards.TryGetValue(id, out var card) ? card.PhysicalCard : null;

    private void ConfigureDesktopSurface()
    {
        Title = "Infinite Desktop Composer · Обзор рабочего стола";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        MinWidth = MinHeight = 0;
        OverviewRoot.Margin = new Thickness(0);
        foreach (var element in new FrameworkElement[] { EditorHeading, EditorToolbar, EditorWindowList, EditorInspector, EditorFooter })
            element.Visibility = Visibility.Collapsed;
        OverviewBody.ColumnDefinitions[0].Width = new GridLength(0);
        OverviewBody.ColumnDefinitions[2].Width = new GridLength(0);
        OverviewCanvasBorder.BorderThickness = new Thickness(0);
        OverviewCanvasBorder.CornerRadius = new CornerRadius(0);
        DesktopHint.Visibility = Visibility.Visible;
        SourceInitialized += (_, _) =>
        {
            desktopSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            desktopSource?.AddHook(DesktopWindowMessage);
        };
        PreviewMouseDown += OnDesktopMouseDown;
        PreviewMouseMove += OnDesktopMouseMove;
        PreviewMouseUp += OnDesktopMouseUp;
        LostMouseCapture += (_, _) => desktopPan = null;
    }

    private void LoadDesktopSurface()
    {
        if (desktop is null || desktopNavigation is null) return;
        var bounds = desktop.Bounds;
        desktopPlacement = true;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Left = bounds.Left / dpi.DpiScaleX;
            Top = bounds.Top / dpi.DpiScaleY;
            Width = bounds.Width / dpi.DpiScaleX;
            Height = bounds.Height / dpi.DpiScaleY;
            // Native placement is authoritative: virtual-desktop bounds are physical pixels,
            // and one fullscreen HWND can span monitors with different scale settings.
            if (!DesktopSetWindowPos(new WindowInteropHelper(this).Handle, 0, bounds.Left, bounds.Top,
                checked((int)bounds.Width), checked((int)bounds.Height), 0x0004 | 0x0200)) // NOZORDER | NOOWNERZORDER
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not place the desktop overview.");
            UpdateLayout();
            view = desktopNavigation.View;
        }
        finally { desktopPlacement = false; }
        desktopPlacementReady = true;
        ApplyDesktopWheel(desktop.Pointer, desktop.WheelDelta);
        if (!closed) RenderCards();
    }

    /// <summary>Consumes a coalesced physical-screen wheel request on the owning Dispatcher.</summary>
    internal void ApplyDesktopWheel(ScreenPoint pointer, int delta)
    {
        Dispatcher.VerifyAccess();
        if (closed || desktopCloseQueued || desktop is null || desktopNavigation is null || CurrentDraft is null) return;
        var x = pointer.X - desktop.Bounds.Left;
        var y = pointer.Y - desktop.Bounds.Top;
        if (!double.IsFinite(x) || !double.IsFinite(y) ||
            !desktopNavigation.TryWheel(new(x, y), delta, desktopPan is not null, out var accepted)) return;
        view = desktopNavigation.View;
        if (accepted is not null)
        {
            DesktopViewAccepted?.Invoke(this, accepted);
            if (!closed) CancelOverview();
            return;
        }
        RenderCards();
    }

    private void NavigateDesktopCard(Guid id)
    {
        if (desktopNavigation is null || desktopNavigation.IsFinished || desktopCloseQueued || applying ||
            CurrentDraft?.Layout.Windows.SingleOrDefault(window => window.Id == id) is not { State: SavedWindowState.Normal } ||
            !sources.TryGetValue(id, out var source) || source.Outcome != MotionOutcome.Applied) return;
        desktopNavigation.Cancel();
        NavigateWindowRequested?.Invoke(this, id);
        if (!closed) CancelOverview();
    }

    private void OnDesktopMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || Keyboard.Modifiers != ModifierKeys.None || desktopNavigation is null ||
            desktopNavigation.IsFinished || desktopCloseQueued || closed || CurrentDraft is null) return;
        desktopPan = new(desktopNavigation.View, PhysicalPointer(e.GetPosition(OverviewCanvas)));
        if (!OverviewCanvas.CaptureMouse()) { desktopPan = null; return; }
        e.Handled = true;
    }

    private void OnDesktopMouseMove(object sender, MouseEventArgs e)
    {
        if (desktopPan is not { } pan || desktopNavigation is null) return;
        if (e.MiddleButton != MouseButtonState.Pressed) { EndDesktopPan(); return; }
        ApplyDesktopPan(pan.View, pan.Pointer, PhysicalPointer(e.GetPosition(OverviewCanvas)));
        e.Handled = true;
    }

    private void OnDesktopMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || desktopPan is not { } pan || desktopNavigation is null) return;
        ApplyDesktopPan(pan.View, pan.Pointer, PhysicalPointer(e.GetPosition(OverviewCanvas)));
        EndDesktopPan();
        e.Handled = true;
    }

    internal bool PanDesktopBy(double physicalDx, double physicalDy)
    {
        Dispatcher.VerifyAccess();
        return double.IsFinite(physicalDx) && double.IsFinite(physicalDy) &&
            ApplyDesktopPan(view, new(0, 0), new(physicalDx, physicalDy));
    }

    private bool ApplyDesktopPan(CameraState initial, ScreenPoint start, ScreenPoint pointer)
    {
        if (closed || desktopCloseQueued || CurrentDraft is null || desktopNavigation?.TryPan(initial, start, pointer) != true) return false;
        view = desktopNavigation.View;
        RenderCards();
        return true;
    }

    private void EndDesktopPan()
    {
        desktopPan = null;
        OverviewCanvas.ReleaseMouseCapture();
    }

    private nint DesktopWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is not (0x007E or 0x02E0) || closed || desktopCloseQueued) return 0;
        // Moving our initial HWND can negotiate its initial monitor DPI; an actual
        // display-topology change always invalidates the supplied physical bounds.
        if (message == 0x02E0 && (desktopPlacement || !desktopPlacementReady)) return 0;
        // Never close a WPF HWND or dispose DWM relationships in the native message callback.
        desktopCloseQueued = true;
        desktopNavigation?.Cancel();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => { if (!closed) CancelOverview(); }));
        return 0;
    }

    private void ReleaseDesktopSurface()
    {
        desktopNavigation?.Cancel();
        desktopPan = null;
        desktopSource?.RemoveHook(DesktopWindowMessage);
        desktopSource = null;
    }

    private sealed record DesktopPan(CameraState View, ScreenPoint Pointer);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DesktopSetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
