using System.Text;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Input;

internal static class WindowsDesktopSurfaceHitTest
{
    // Only bounded user32 queries: no process handles, paths, registry or Explorer IPC in a hook.
    internal static bool IsDesktopSurface(ScreenPoint pointer)
    {
        var hit = Native.WindowFromPoint(new Native.Point { X = (int)pointer.X, Y = (int)pointer.Y });
        if (hit == 0) return false;
        var root = Native.GetAncestor(hit, 2); // GA_ROOT includes the desktop icon hierarchy.
        var shell = Native.GetShellWindow();
        if (root == 0 || shell == 0
            || Native.GetWindowThreadProcessId(shell, out var shellProcessId) == 0
            || Native.GetWindowThreadProcessId(root, out var rootProcessId) == 0) return false;
        var rootClass = new StringBuilder(256);
        return Native.GetClassNameW(root, rootClass, rootClass.Capacity) > 0
            && IsShellDesktopRoot(rootClass.ToString(), rootProcessId, shellProcessId);
    }

    internal static bool IsShellDesktopRoot(string rootClass, uint rootProcessId, uint shellProcessId)
        => shellProcessId != 0 && rootProcessId == shellProcessId && rootClass is "Progman" or "WorkerW";
}
