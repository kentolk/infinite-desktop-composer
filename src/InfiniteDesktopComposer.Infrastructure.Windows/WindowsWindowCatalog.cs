using InfiniteDesktopComposer.Application.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace InfiniteDesktopComposer.Infrastructure.Windows;

public sealed class WindowsWindowCatalog : IWindowCatalog
{
    /// <summary>Fresh production security/classification probe for one HWND; never grants mutation permission.</summary>
    public WindowDiagnostic? Inspect(nint handle, DiagnosticOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new ScanContext(options, CancellationToken.None).Run(handle).Windows.SingleOrDefault();
    }
    /// <summary>
    /// Reads a desktop snapshot. Windows may disappear at any point; each failed probe is retained.
    /// Native outer rectangles are read under a temporary per-monitor-v2 context on this thread.
    /// Window DPI is the target window's reported DPI, not an assertion about monitor DPI.
    /// </summary>
    public WindowScanResult Scan(DiagnosticOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        var scan = new ScanContext(options, cancellationToken);
        return scan.Run();
    }

    private sealed record ProcessMetadata(string Name, string? Path, WindowAccess Access,
        ProtectionState Protection, uint? Integrity);

    private sealed class ScanContext(DiagnosticOptions options, CancellationToken cancellationToken)
    {
        private readonly List<WindowDiagnostic> windows = [];
        private readonly List<MonitorDiagnostic> monitors = [];
        private readonly List<ProbeFailure> failures = [];
        private readonly Dictionary<uint, ProcessMetadata> processes = [];
        private readonly nint shell = NativeMethods.GetShellWindow();
        private readonly nint desktop = NativeMethods.GetDesktopWindow();
        private uint? currentIntegrity;
        private bool physicalGeometry;

        internal WindowScanResult Run(nint? target = null)
        {
            // This changes only the scanner thread's coordinate interpretation and is restored.
            var previousDpi = NativeMethods.SetThreadDpiAwarenessContext(-4);
            physicalGeometry = previousDpi != 0;
            if (!physicalGeometry) Failure(null, "SetThreadDpiAwarenessContext");
            try
            {
                using (var current = NativeMethods.OpenProcess(0x1000, false, (uint)Environment.ProcessId))
                {
                    if (current.IsInvalid) Failure(null, "OpenProcess(current)");
                    else currentIntegrity = ReadIntegrity(current, null);
                }

                if (target is { } single)
                {
                    try { ReadWindow(single); }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    { failures.Add(new ProbeFailure(single, "ReadWindow", null, exception.Message)); }
                    return new WindowScanResult(windows, monitors, failures);
                }

                NativeMethods.WindowCallback windowCallback = (window, _) =>
                {
                    if (cancellationToken.IsCancellationRequested) return false;
                    try { ReadWindow(window); }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        failures.Add(new ProbeFailure(window, "ReadWindow", null, exception.Message));
                    }
                    return true; // An individual failure must never abort the desktop enumeration.
                };
                Marshal.SetLastPInvokeError(0);
                if (!NativeMethods.EnumWindows(windowCallback, 0) && !cancellationToken.IsCancellationRequested)
                    Failure(null, "EnumWindows");
                GC.KeepAlive(windowCallback);
                cancellationToken.ThrowIfCancellationRequested();

                var persistentIds = Coordinates.WindowsMonitorIdentityReader.Read();
                NativeMethods.MonitorCallback monitorCallback = (nint monitor, nint _, ref NativeMethods.Rect rectangle, nint parameter) =>
                {
                    if (cancellationToken.IsCancellationRequested) return false;
                    try
                    {
                        var information = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(), Device = "" };
                        if (NativeMethods.GetMonitorInfoW(monitor, ref information))
                        {
                            var dpi = Coordinates.MonitorDpiProbe.Measure(monitor, information.Monitor, failures);
                            // DISPLAYn/HMONITOR only join this snapshot to an unambiguous device path.
                            monitors.Add(new MonitorDiagnostic(monitor, information.Device,
                                ToPixelRect(information.Monitor), ToPixelRect(information.Work), (information.Flags & 1) != 0,
                                PersistentDeviceId: persistentIds.GetValueOrDefault(information.Device), EffectiveDpiX: dpi, EffectiveDpiY: dpi));
                        }
                        else Failure(monitor, "GetMonitorInfoW");
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        failures.Add(new ProbeFailure(monitor, "ReadMonitor", null, exception.Message));
                    }
                    return true;
                };
                Marshal.SetLastPInvokeError(0);
                if (!NativeMethods.EnumDisplayMonitors(0, 0, monitorCallback, 0) && !cancellationToken.IsCancellationRequested)
                    Failure(null, "EnumDisplayMonitors");
                GC.KeepAlive(monitorCallback);
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                if (previousDpi != 0 && NativeMethods.SetThreadDpiAwarenessContext(previousDpi) == 0)
                    Failure(null, "SetThreadDpiAwarenessContext(restore)");
            }
            return new WindowScanResult(windows, monitors, failures);
        }

        private void ReadWindow(nint window)
        {
            var thread = NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (thread == 0 || processId == 0)
            {
                Failure(window, "GetWindowThreadProcessId");
                return;
            }

            var className = new StringBuilder(512);
            if (NativeMethods.GetClassNameW(window, className, className.Capacity) == 0)
                Failure(window, "GetClassNameW");
            var title = ReadTitle(window);
            if (!processes.TryGetValue(processId, out var process))
                processes[processId] = process = ReadProcess(processId, window);

            var style = ReadStyle(window, -16, out var styleAvailable);
            var extendedStyle = ReadStyle(window, -20, out var extendedStyleAvailable);
            PixelRect? bounds = null;
            if (NativeMethods.GetWindowRect(window, out var nativeBounds))
            {
                if (physicalGeometry) bounds = ToPixelRect(nativeBounds);
            }
            else Failure(window, "GetWindowRect");

            bool? cloaked = null;
            var cloakResult = NativeMethods.GetDwmInt(window, 14, out var cloak, sizeof(uint));
            if (cloakResult >= 0) cloaked = cloak != 0;
            else HResultFailure(window, "DwmGetWindowAttribute(CLOAKED)", cloakResult);

            PixelRect? frameBounds = null;
            var frameResult = NativeMethods.GetDwmRect(window, 9, out var frame, (uint)Marshal.SizeOf<NativeMethods.Rect>());
            if (frameResult >= 0) frameBounds = ToPixelRect(frame);
            else HResultFailure(window, "DwmGetWindowAttribute(EXTENDED_FRAME_BOUNDS)", frameResult);

            var capture = ProtectionState.Unknown;
            if (NativeMethods.GetWindowDisplayAffinity(window, out var affinity))
                capture = affinity == 0 ? ProtectionState.None : ProtectionState.Protected;
            else Failure(window, "GetWindowDisplayAffinity");

            var dpi = NativeMethods.GetDpiForWindow(window);
            if (dpi == 0) failures.Add(new ProbeFailure(window, "GetDpiForWindow", null, "Window DPI is unavailable."));
            var facts = new WindowFacts(window, checked((int)processId), process.Name, title, className.ToString())
            {
                ExecutablePath = process.Path,
                Bounds = bounds,
                FrameBounds = frameBounds,
                Dpi = dpi,
                OwnerHandle = NativeMethods.GetWindow(window, 4), // GW_OWNER
                Style = style,
                ExtendedStyle = extendedStyle,
                IsVisible = NativeMethods.IsWindowVisible(window),
                IsCloaked = cloaked,
                IsEnabled = NativeMethods.IsWindowEnabled(window),
                IsMinimized = NativeMethods.IsIconic(window),
                IsMaximized = NativeMethods.IsZoomed(window),
                IsSystemWindow = window == shell || window == desktop || IsShellClass(className.ToString()),
                Access = styleAvailable && extendedStyleAvailable ? process.Access : WindowAccess.Unavailable,
                ProcessProtection = process.Protection,
                CaptureProtection = capture,
                HasHigherIntegrity = process.Integrity is { } target && currentIntegrity is { } current ? target > current : null,
            };

            // HWNDs are transient. Never retain eligibility after it disappeared or changed owner.
            var finalThread = NativeMethods.GetWindowThreadProcessId(window, out var finalProcessId);
            if (!NativeMethods.IsWindow(window) || finalThread != thread || finalProcessId != processId)
            {
                failures.Add(new ProbeFailure(window, "RevalidateWindow", null, "Window disappeared or changed identity during the scan."));
                facts = facts with { Access = WindowAccess.Unavailable };
            }
            windows.Add(new WindowDiagnostic(facts, WindowClassifier.Classify(facts, options)));
        }

        private string ReadTitle(nint window)
        {
            Marshal.SetLastPInvokeError(0);
            var length = NativeMethods.GetWindowTextLengthW(window);
            if (length == 0 && Marshal.GetLastPInvokeError() != 0) Failure(window, "GetWindowTextLengthW");
            var text = new StringBuilder(Math.Min(Math.Max(length + 1, 2), 32768));
            Marshal.SetLastPInvokeError(0);
            if (NativeMethods.GetWindowTextW(window, text, text.Capacity) == 0 && Marshal.GetLastPInvokeError() != 0)
                Failure(window, "GetWindowTextW");
            return text.ToString();
        }

        private long ReadStyle(nint window, int index, out bool available)
        {
            Marshal.SetLastPInvokeError(0);
            var value = IntPtr.Size == 8 ? NativeMethods.GetWindowLongPtr64(window, index) : NativeMethods.GetWindowLong32(window, index);
            available = value != 0 || Marshal.GetLastPInvokeError() == 0;
            if (!available) Failure(window, index == -16 ? "GetWindowLongPtr(STYLE)" : "GetWindowLongPtr(EXSTYLE)");
            return (uint)(nuint)value;
        }

        private ProcessMetadata ReadProcess(uint processId, nint window)
        {
            using var process = NativeMethods.OpenProcess(0x1000, false, processId); // QUERY_LIMITED_INFORMATION only.
            if (process.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                Failure(window, "OpenProcess", error);
                return new ProcessMetadata("", null, error == 5 ? WindowAccess.Restricted : WindowAccess.Unavailable,
                    ProtectionState.Unknown, null);
            }

            var path = new StringBuilder(32768);
            var capacity = (uint)path.Capacity;
            string? executablePath = null;
            if (NativeMethods.QueryFullProcessImageNameW(process, 0, path, ref capacity)) executablePath = path.ToString();
            else Failure(window, "QueryFullProcessImageNameW");

            var protection = ProtectionState.Unknown;
            if (NativeMethods.GetProcessInformation(process, 7, out var level, sizeof(uint))) // ProcessProtectionLevelInfo.
            {
                if (level == 0xFFFFFFFE) protection = ProtectionState.None; // PROTECTION_LEVEL_NONE, not zero!
                else if (level <= 8) protection = ProtectionState.Protected;
                else failures.Add(new ProbeFailure(window, "GetProcessInformation(ProtectionLevel)", null, "Unrecognized process protection level."));
            }
            else Failure(window, "GetProcessInformation(ProtectionLevel)");

            var integrity = ReadIntegrity(process, window);
            var access = WindowAccess.Accessible;
            if (!NativeMethods.GetExitCodeProcess(process, out var exitCode))
            {
                Failure(window, "GetExitCodeProcess");
                access = WindowAccess.Unavailable;
            }
            else if (exitCode != 259)
            {
                failures.Add(new ProbeFailure(window, "GetExitCodeProcess", null, "Process exited during observation."));
                access = WindowAccess.Unavailable;
            }
            return new ProcessMetadata(executablePath is null ? "" : Path.GetFileNameWithoutExtension(executablePath),
                executablePath, access, protection, integrity);
        }

        private uint? ReadIntegrity(SafeProcessHandle process, nint? window)
        {
            if (!NativeMethods.OpenProcessToken(process, 0x0008, out var token)) // TOKEN_QUERY.
            {
                Failure(window, "OpenProcessToken");
                token.Dispose();
                return null;
            }
            using (token)
            {
                NativeMethods.GetTokenInformation(token, 25, 0, 0, out var needed); // TokenIntegrityLevel.
                var error = Marshal.GetLastPInvokeError();
                if (needed == 0 || error != 122 || needed > 65536)
                {
                    Failure(window, "GetTokenInformation(size)", error);
                    return null;
                }
                var buffer = Marshal.AllocHGlobal(checked((int)needed));
                try
                {
                    if (!NativeMethods.GetTokenInformation(token, 25, buffer, needed, out _))
                    {
                        Failure(window, "GetTokenInformation(IntegrityLevel)");
                        return null;
                    }
                    var sid = Marshal.ReadIntPtr(buffer); // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES.Sid.
                    if (!NativeMethods.IsValidSid(sid))
                    {
                        failures.Add(new ProbeFailure(window, "TokenIntegritySid", null, "Integrity SID is invalid."));
                        return null;
                    }
                    var count = Marshal.ReadByte(NativeMethods.GetSidSubAuthorityCount(sid));
                    if (count == 0)
                    {
                        failures.Add(new ProbeFailure(window, "TokenIntegritySid", null, "Integrity SID has no RID."));
                        return null;
                    }
                    return unchecked((uint)Marshal.ReadInt32(NativeMethods.GetSidSubAuthority(sid, (uint)(count - 1))));
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        private void Failure(nint? window, string operation, int? error = null)
        {
            var nativeError = error ?? Marshal.GetLastPInvokeError();
            failures.Add(new ProbeFailure(window, operation, nativeError,
                nativeError == 0 ? "Native API returned failure without extended error information." : new Win32Exception(nativeError).Message));
        }

        private void HResultFailure(nint window, string operation, int result) =>
            failures.Add(new ProbeFailure(window, operation, result, $"DWM returned HRESULT 0x{result:X8}."));

        private static PixelRect ToPixelRect(NativeMethods.Rect value) => new(value.Left, value.Top, value.Right, value.Bottom);

        // These are shell surfaces; ordinary explorer.exe folder windows remain eligible.
        private static bool IsShellClass(string name) => name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32769";
    }
}
