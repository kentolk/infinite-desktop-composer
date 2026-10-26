using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Persistence;

namespace InfiniteDesktopComposer.Diagnostics;

/// <summary>Exercises only the probe's own HUD. Call on the UI dispatcher, with native runners serialized.</summary>
internal static class HudSmokeProbe
{
    internal static async Task<HudSmokeEvidence> RunAsync(Func<DesktopTopology> topology)
    {
        bool styles = false, hitTest = false, foreground = false, placed = false, smooth = false,
            hidden = false, repeat = false, disabled = false, disposed = false, failureRecovery = false;
        double midOpacity = 0;
        string? error = null;
        HudWindow? hud = null;
        try
        {
            hud = new(topology);
            hud.Configure(new(visibleFor: TimeSpan.FromMilliseconds(120), fadeDuration: TimeSpan.FromMilliseconds(500)));
            var before = GetForegroundWindow();
            hud.ShowStatus("HUD · проверка состояния");
            var handle = hud.NativeHandle;
            foreground = before == GetForegroundWindow() && !hud.IsActive;
            var bits = HudWindow.GetExtendedStyle(handle);
            const long expected = 0x08000000L | 0x00080000L | 0x20L | 0x80L; // NOACTIVATE/LAYERED/TRANSPARENT/TOOLWINDOW
            styles = (bits & expected) == expected && (bits & 0x40000) == 0 && !hud.ShowInTaskbar;
            hitTest = SendMessageW(handle, 0x0084, 0, 0) == -1 && SendMessageW(handle, 0x0021, 0, 0) == 3;
            if (GetWindowRect(handle, out var bounds) && hud.Placement is { } plan)
            {
                var area = plan.Monitor.WorkArea;
                placed = bounds.Left >= area.Left && bounds.Top >= area.Top && bounds.Right <= area.Right
                    && bounds.Bottom <= area.Bottom && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top;
            }
            smooth = await UntilAsync(() => hud.IsVisible && hud.Opacity is > .05 and < .95, TimeSpan.FromSeconds(2));
            midOpacity = hud.Opacity;
            hidden = await UntilAsync(() => !hud.IsVisible && hud.Opacity == 0 && !IsWindowVisible(handle), TimeSpan.FromSeconds(2));

            hud.Configure(new(visibleFor: TimeSpan.FromMilliseconds(120), fadeDuration: TimeSpan.FromMilliseconds(600)));
            hud.ShowStatus("HUD · первое сообщение");
            await Task.Delay(250);
            var replacementTime = Stopwatch.StartNew();
            hud.ShowStatus("HUD · новое сообщение");
            await Task.Delay(530);
            // The previous status has expired, while the replacement still has time remaining.
            repeat = replacementTime.Elapsed < TimeSpan.FromMilliseconds(720) && hud.IsVisible && hud.Opacity > 0;
            hud.Configure(new(enabled: false));
            hud.ShowStatus("Это сообщение отключено");
            disabled = !hud.IsVisible && hud.Opacity == 0 && !IsWindowVisible(handle);
            failureRecovery = await VerifyFailureRecoveryAsync(topology);
            hud.Dispose();
            hud.ShowStatus("Закрытый HUD не возобновляется");
            disposed = !IsWindow(handle) && !hud.IsVisible && hud.Opacity == 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            error = exception.GetType().Name;
        }
        finally { hud?.Dispose(); }
        return new(styles && hitTest && foreground && placed && smooth && hidden && repeat && disabled && disposed && failureRecovery && error is null,
            styles, hitTest, foreground, placed, smooth, hidden, repeat, disabled, disposed, midOpacity, error, failureRecovery);
    }

    private static async Task<bool> VerifyFailureRecoveryAsync(Func<DesktopTopology> topology)
    {
        // Every native operation remains limited to these probe-owned HUD handles.
        var live = topology();
        var monitor = live.Monitors.FirstOrDefault(value => value.Dpi is not null);
        if (monitor is null) return false;
        const string savedMonitor = "IDC-HUD-failure-probe-disconnected";
        var reconnected = new DesktopTopology([new(monitor.RuntimeId, monitor.Bounds, monitor.WorkArea,
            true, monitor.Dpi, savedMonitor)]);
        bool topologyFails = false, nativeFails = false, reconnect = false;
        var reported = 0;
        DesktopTopology Read() => topologyFails ? throw new InvalidOperationException("injected topology failure") : reconnect ? reconnected : live;
        using var owned = new HudWindow(Read, _ => reported++, (handle, plan) =>
        {
            if (nativeFails) throw new Win32Exception(5, "injected owned HUD placement failure");
            HudWindow.PlaceNative(handle, plan);
        });
        owned.Configure(new(monitorId: savedMonitor, visibleFor: TimeSpan.FromSeconds(3)));
        bool Hidden() => !owned.IsVisible && owned.Opacity == 0 && !IsWindowVisible(owned.NativeHandle) && owned.Placement is null;
        for (var kind = 0; kind < 2; kind++)
        {
            owned.ShowStatus("HUD · before refresh failure");
            if (!owned.IsVisible || owned.Opacity <= 0) return false;
            topologyFails = kind == 0; nativeFails = kind == 1;
            SendMessageW(owned.NativeHandle, 0x007E, 0, 0); // queued WM_DISPLAYCHANGE placement path
            if (!await UntilAsync(Hidden, TimeSpan.FromSeconds(2))) return false;
            owned.ShowStatus("HUD · ordinary status failure");
            if (!Hidden()) return false;
            topologyFails = nativeFails = false;
            reconnect = true;
            owned.ShowStatus("HUD · recovered");
            if (!owned.IsVisible || owned.Opacity <= 0 || owned.Placement?.Monitor.PersistentId != savedMonitor) return false;
        }
        return reported == 4;
    }

    private static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            if (condition()) return true;
            await Task.Delay(16);
        } while (watch.Elapsed < timeout);
        return condition();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
}

internal sealed record HudSmokeEvidence(bool Passed, bool NativeStyles, bool TransparentHitTest, bool ForegroundUnchanged,
    bool PlacementInsideWorkArea, bool SmoothFade, bool HiddenAtZero, bool RepeatSafe, bool DisabledHidden,
    bool DisposeSafe, double MidFadeOpacity, string? ErrorType, bool FailureRecovery);
