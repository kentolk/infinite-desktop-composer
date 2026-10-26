using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace InfiniteDesktopComposer.Diagnostics;

/// <summary>The optional HUD owns failures from its topology and native surface.</summary>
internal static class HudFailureBoundary
{
    internal static bool TryRun(Action action, Action hide, Action<Exception>? diagnostic = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(hide);
        try { action(); return true; }
        catch (Exception error) when (IsSurfaceFailure(error))
        {
            // Opacity is cleared before native hiding; even a second native failure leaves no visible pixels.
            try { hide(); } catch (Exception hideError) when (IsSurfaceFailure(hideError)) { }
            try { diagnostic?.Invoke(error); }
            catch (Exception diagnosticError) when (diagnosticError is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) { }
            return false;
        }
    }

    private static bool IsSurfaceFailure(Exception error) =>
        error is Win32Exception or ExternalException or InvalidOperationException or IOException;
}
