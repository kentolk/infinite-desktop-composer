using System.Runtime.InteropServices;
using System.Text;

namespace InfiniteDesktopComposer.WindowProbes;

internal static class Native
{
    internal const uint MoveFlags = 0x0010 | 0x0004 | 0x0200 | 0x4000; // NOACTIVATE | NOZORDER | NOOWNERZORDER | ASYNCWINDOWPOS
    [StructLayout(LayoutKind.Sequential)] internal struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => checked(Right - Left);
        public readonly int Height => checked(Bottom - Top);
        public readonly bool Same(Rect other) => Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
        public readonly bool Intersects(Rect other) => Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
        public override readonly string ToString() => $"({Left}, {Top}) {Width} × {Height}";
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct Placement
    {
        public uint Length, Flags, ShowCommand;
        public Point Minimum, Maximum;
        public Rect Normal;
        public static Placement Empty() => new() { Length = (uint)Marshal.SizeOf<Placement>() };
    }
    [StructLayout(LayoutKind.Sequential)] internal struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
    }
    internal delegate bool EnumProc(nint handle, nint data);
    internal delegate bool MonitorProc(nint monitor, nint dc, ref Rect bounds, nint data);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowTextW(nint window, StringBuilder title, int capacity);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPlacement(nint window, in Placement placement);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumWindows(EnumProc callback, nint data);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    internal static Rect ReadRect(nint window) => GetWindowRect(window, out var rect) ? rect : throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    internal static string Title(nint window)
    {
        var title = new StringBuilder(1024);
        GetWindowTextW(window, title, title.Capacity);
        return title.ToString();
    }
    internal static IReadOnlyList<Rect> Monitors()
    {
        var result = new List<Rect>();
        MonitorProc callback = (nint monitor, nint _, ref Rect __, nint ___) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref info)) result.Add(info.Bounds);
            return true;
        };
        if (!EnumDisplayMonitors(0, 0, callback, 0) || result.Count == 0) throw new InvalidOperationException("Cannot read monitor bounds for the probe.");
        GC.KeepAlive(callback);
        return result;
    }
}
