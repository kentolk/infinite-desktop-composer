using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Hud;
using InfiniteDesktopComposer.Application.Persistence;

namespace InfiniteDesktopComposer.Diagnostics;

/// <summary>A transient status surface. Its owned layered HWND never accepts activation or pointer input.</summary>
public partial class HudWindow : Window, IDisposable
{
    private readonly Func<DesktopTopology> topology;
    private readonly Action<Exception>? diagnostic;
    private readonly Action<nint, HudPlacementPlan> place;
    private HudPreferences preferences = HudPreferences.Default;
    private HwndSource? source;
    private long generation;
    private bool disposed, placementQueued;

    internal HudWindow(Func<DesktopTopology> topology, Action<Exception>? diagnostic = null,
        Action<nint, HudPlacementPlan>? place = null)
    {
        this.topology = topology ?? throw new ArgumentNullException(nameof(topology));
        this.diagnostic = diagnostic;
        this.place = place ?? PlaceNative;
        InitializeComponent();
        SourceInitialized += (_, _) => InitializeNative();
        Closed += (_, _) => Release();
    }

    internal nint NativeHandle => source?.Handle ?? 0;
    internal HudPlacementPlan? Placement { get; private set; }

    internal void Configure(HudPreferences value)
    {
        Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(value);
        if (disposed) return;
        preferences = value;
        StopAndHide();
    }

    internal void ShowStatus(string text)
    {
        Dispatcher.VerifyAccess();
        if (disposed || !preferences.Enabled || string.IsNullOrWhiteSpace(text)) return;
        HudFailureBoundary.TryRun(() => ShowStatusCore(text), FailClosed, diagnostic);
    }

    private void ShowStatusCore(string text)
    {
        StopAndHide();
        StatusText.Text = text;
        _ = new WindowInteropHelper(this).EnsureHandle();
        // First show is fully transparent; physical placement is applied before any visible pixel.
        Show();
        RefreshPlacement();
        if (!IsVisible) return;
        Opacity = 1;
        var current = generation;
        var fade = new DoubleAnimation(1, 0, new Duration(preferences.FadeDuration))
        {
            BeginTime = preferences.VisibleFor,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        fade.Completed += (_, _) =>
        {
            if (disposed || generation != current) return;
            StopAndHide();
        };
        BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    internal void RefreshPlacement()
    {
        Dispatcher.VerifyAccess();
        if (disposed || !IsVisible || source is null) return;
        HudFailureBoundary.TryRun(RefreshPlacementCore, FailClosed, diagnostic);
    }

    private void RefreshPlacementCore()
    {
        if (!HudPlacement.TryCreate(topology(), preferences.MonitorId, out var plan))
        {
            Placement = null;
            StopAndHide();
            return;
        }
        Placement = plan;
        var bounds = plan!.Bounds;
        var dpi = plan.Monitor.Dpi!;
        Width = bounds.Width / dpi.ScaleX;
        Height = bounds.Height / dpi.ScaleY;
        place(source!.Handle, plan);
    }

    internal static void PlaceNative(nint handle, HudPlacementPlan plan)
    {
        var bounds = plan.Bounds;
        if (!SetWindowPos(handle, new nint(-1), bounds.Left, bounds.Top, checked((int)bounds.Width),
                checked((int)bounds.Height), 0x0010 | 0x0200)) // NOACTIVATE | NOOWNERZORDER
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not place the owned status window.");
    }

    private void FailClosed()
    {
        Placement = null;
        StopAndHide();
    }

    private void InitializeNative()
    {
        source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)
            ?? throw new InvalidOperationException("Status HWND source is unavailable.");
        source.AddHook(WindowMessage);
        var style = GetExtendedStyle(source.Handle);
        // NOACTIVATE | TRANSPARENT | TOOLWINDOW; remove APPWINDOW even if a future WPF style adds it.
        var wanted = (style | 0x08000000L | 0x20L | 0x80L) & ~0x40000L;
        Marshal.SetLastPInvokeError(0);
        var previous = IntPtr.Size == 8 ? SetWindowLongPtrW(source.Handle, -20, new nint(wanted))
            : new nint(SetWindowLongW(source.Handle, -20, checked((int)wanted)));
        if (previous == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0084) { handled = true; return new nint(-1); } // HTTRANSPARENT
        if (message == 0x0021) { handled = true; return new nint(3); } // MA_NOACTIVATE
        if (message is 0x02E0 or 0x007E or 0x001A) QueuePlacement(); // DPI/display/work-area changes
        return 0;
    }

    private void QueuePlacement()
    {
        if (disposed || placementQueued || !IsVisible) return;
        placementQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            placementQueued = false;
            if (!disposed && IsVisible) RefreshPlacement();
        }));
    }

    private void StopAndHide()
    {
        generation++;
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        Hide();
    }

    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (disposed) return;
        StopAndHide();
        Release();
        Close();
    }

    private void Release()
    {
        if (disposed) return;
        disposed = true;
        generation++;
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        source?.RemoveHook(WindowMessage);
        source = null;
    }

    internal static long GetExtendedStyle(nint handle) => IntPtr.Size == 8 ? GetWindowLongPtrW(handle, -20).ToInt64()
        : GetWindowLongW(handle, -20);

    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowLongW(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
}
