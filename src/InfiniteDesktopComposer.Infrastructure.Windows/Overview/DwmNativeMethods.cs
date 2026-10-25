using System.Runtime.InteropServices;
using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Overview;

internal static class DwmNativeMethods
{
    [StructLayout(LayoutKind.Sequential)] internal struct Size { internal int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal static Rect From(PixelRect value) => new() { Left = value.Left, Top = value.Top, Right = value.Right, Bottom = value.Bottom };
    }
    // DWORD + RECT + RECT + BYTE/padding + BOOL + BOOL = 48 bytes on x86 and x64.
    [StructLayout(LayoutKind.Sequential)] internal struct ThumbnailProperties
    {
        internal uint Flags;
        internal Rect Destination, Source;
        internal byte Opacity;
        internal int Visible, SourceClientAreaOnly;
    }
    [DllImport("dwmapi.dll")] internal static extern int DwmRegisterThumbnail(nint destination, nint source, out nint registration);
    [DllImport("dwmapi.dll")] internal static extern int DwmQueryThumbnailSourceSize(nint registration, out Size size);
    [DllImport("dwmapi.dll")] internal static extern int DwmUpdateThumbnailProperties(nint registration, in ThumbnailProperties properties);
    [DllImport("dwmapi.dll")] internal static extern int DwmUnregisterThumbnail(nint registration);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetClientRect(nint window, out Rect rectangle);
}
