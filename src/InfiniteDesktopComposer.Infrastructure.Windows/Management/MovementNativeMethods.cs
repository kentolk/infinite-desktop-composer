using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Management;

internal static class MovementNativeMethods
{
    internal const uint MoveFlags = 0x0010 | 0x0004 | 0x0200; // NOACTIVATE | NOZORDER | NOOWNERZORDER, deliberately synchronous.
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct Placement
    {
        public uint Length, Flags, ShowCommand;
        public Point Minimum, Maximum;
        public NativeMethods.Rect Normal;
        public static Placement Empty() => new() { Length = (uint)Marshal.SizeOf<Placement>() };
    }
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint BeginDeferWindowPos(int count);
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint DeferWindowPos(nint batch, nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EndDeferWindowPos(nint batch);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPlacement(nint window, in Placement placement);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetPropW(nint window, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint GetPropW(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint RemovePropW(nint window, string name);

    internal sealed class PhysicalDpiScope : IDisposable
    {
        private readonly nint previous = NativeMethods.SetThreadDpiAwarenessContext(-4);
        internal bool Active => previous != 0;
        public void Dispose() { if (previous != 0) NativeMethods.SetThreadDpiAwarenessContext(previous); }
    }
    internal static PixelRect ToPixel(NativeMethods.Rect value) => new(value.Left, value.Top, value.Right, value.Bottom);
    internal static NativeMethods.Rect ToNative(PixelRect value) => new() { Left = value.Left, Top = value.Top, Right = value.Right, Bottom = value.Bottom };
}
