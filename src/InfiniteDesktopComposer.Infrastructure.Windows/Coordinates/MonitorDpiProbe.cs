using InfiniteDesktopComposer.Application.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Coordinates;

/// <summary>Owns an unshown, no-activate top-level probe. Never touches a user HWND.</summary>
internal static class MonitorDpiProbe
{
    internal static uint? Measure(nint monitor, NativeMethods.Rect bounds, ICollection<ProbeFailure> failures)
    {
        nint previous = 0;
        nint probe = 0;
        uint? measured = null;
        var cleanupSucceeded = true;
        void Failure(string operation)
        {
            var error = Marshal.GetLastPInvokeError();
            failures.Add(new ProbeFailure(monitor, operation, error, error == 0 ? "Monitor DPI probe failed." : new Win32Exception(error).Message));
        }
        try
        {
            previous = NativeMethods.SetThreadDpiAwarenessContext(-4); // PMv2 applies at creation.
            if (previous == 0) { Failure("MonitorDpi.SetThreadDpiAwarenessContext"); return null; }
            if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
            {
                failures.Add(new ProbeFailure(monitor, "MonitorDpi.Bounds", null, "Monitor has no positive area."));
                return null;
            }
            probe = NativeMethods.CreateWindowExW(0x08000080, "STATIC", "", 0x80000000,
                bounds.Left, bounds.Top, 1, 1, 0, 0, 0, 0); // NOACTIVATE | TOOLWINDOW, POPUP, no WS_VISIBLE.
            if (probe == 0) { Failure("MonitorDpi.CreateWindowExW"); return null; }
            if (NativeMethods.MonitorFromWindow(probe, 0) != monitor)
            {
                failures.Add(new ProbeFailure(monitor, "MonitorDpi.MonitorFromWindow", null, "Probe was not assigned to the requested monitor."));
                return null;
            }
            var dpi = NativeMethods.GetDpiForWindow(probe);
            if (dpi == 0) Failure("MonitorDpi.GetDpiForWindow");
            else measured = dpi; // Effective Windows scaling is equal on both axes.
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            failures.Add(new ProbeFailure(monitor, "MonitorDpi.Unsupported", null, exception.Message));
        }
        finally
        {
            try
            {
                if (probe != 0 && !NativeMethods.DestroyWindow(probe)) { Failure("MonitorDpi.DestroyWindow"); cleanupSucceeded = false; }
            }
            finally
            {
                if (previous != 0 && NativeMethods.SetThreadDpiAwarenessContext(previous) == 0)
                { Failure("MonitorDpi.RestoreThreadContext"); cleanupSucceeded = false; }
            }
        }
        return cleanupSucceeded ? measured : null;
    }
}
