using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace InfiniteDesktopComposer.WindowProbes;

/// <summary>Independent process fixture. It accepts no external HWND and owns every window it closes.</summary>
internal static class FixtureServer
{
    private static readonly List<nint> windows = [];
    private static readonly WindowProcedure procedure = Dispatch;
    private static bool closing;

    internal static int Run(string[] args)
    {
        if (args.Length is not (5 or 6) || args[0] != "--fixture-server" || args[1] != "--ready-file" ||
            args[3] != "--token" || !Path.IsPathFullyQualified(args[2]) ||
            !Guid.TryParseExact(args[4], "N", out _) || args.Length == 6 && args[5] != "--no-transitions") return 2;
        var readyFile = args[2];
        var token = args[4];
        var disableTransitions = args.Length == 6;
        var transitionResults = new Dictionary<nint, int>();
        var className = "IDC.Phase5.Fixture." + token;
        var instance = Native.GetModuleHandleW(null);
        var registration = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(),
            Procedure = procedure, Instance = instance, ClassName = className };
        if (RegisterClassExW(ref registration) == 0) return 3;
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var handle = Native.CreateWindowExW(0, className, $"IDC Phase5 Fixture {i + 1} {token}",
                    0x00CF0000, 120 + i * 160, 140 + i * 100, 520, 320, 0, 0, instance, 0);
                if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                windows.Add(handle);
                if (disableTransitions)
                {
                    var disabled = 1;
                    var transitionResult = DwmSetWindowAttribute(handle, 3, ref disabled, sizeof(int)); // DWMWA_TRANSITIONS_FORCEDISABLED
                    if (transitionResult != 0) throw new InvalidOperationException($"Owned fixture DWM transition setting failed: HRESULT 0x{transitionResult:X8}.");
                    transitionResults.Add(handle, transitionResult);
                }
                Native.ShowWindow(handle, 4);
            }
            using var process = Process.GetCurrentProcess();
            var payload = new { Token = token, ProcessId = process.Id, TransitionsDisabled = disableTransitions,
                ProcessStartUtcTicks = process.StartTime.ToUniversalTime().Ticks,
                Windows = windows.Select(handle => { var bounds = Native.ReadRect(handle); return new {
                    Handle = handle.ToInt64(), ClassName = className, Title = Native.Title(handle),
                    DwmTransitionHResult = disableTransitions ? transitionResults[handle] : (int?)null,
                    Bounds = new { bounds.Left, bounds.Top, bounds.Right, bounds.Bottom } }; }).ToArray() };
            Directory.CreateDirectory(Path.GetDirectoryName(readyFile)!);
            var temporary = readyFile + "." + token + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, payload);
                stream.Flush(true);
            }
            File.Move(temporary, readyFile, true);
            int result;
            while ((result = GetMessageW(out var message, 0, 0, 0)) > 0)
            {
                TranslateMessage(in message);
                DispatchMessageW(in message);
            }
            return result == 0 ? 0 : 4;
        }
        catch { return 5; }
        finally
        {
            foreach (var handle in windows.ToArray()) if (Native.IsWindow(handle)) Native.DestroyWindow(handle);
            windows.Clear();
            UnregisterClassW(className, instance);
        }
    }

    private static nint Dispatch(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == 0x0010 && !closing) // WM_CLOSE closes all and only this process's fixtures.
        {
            closing = true;
            foreach (var owned in windows.ToArray()) if (Native.IsWindow(owned)) Native.DestroyWindow(owned);
            PostQuitMessage(0);
            return 0;
        }
        if (message == 0x0021) return 3; // MA_NOACTIVATE
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass
    {
        public uint Size, Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Native.Point Point;
        public uint Private;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WindowClass value);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMessageW(out Message message, nint window, uint minimum, uint maximum);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(in Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessageW(in Message message);
}
