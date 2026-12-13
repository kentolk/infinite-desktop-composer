using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Management;

/// <summary>
/// Native phantom activation. A minimized origin is restored in place with ShowWindow, after which
/// the engine's normal projection re-seats it at its canvas rectangle. A closed origin is relaunched
/// as a fresh process; elevation, UWP and missing executables degrade to a false result, never a throw.
/// </summary>
public sealed class WindowsPhantomActivation : IPhantomActivationService, IWindowTitleSource
{
    private const int SwRestore = 9;

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    public Task<bool> RestoreAsync(PhantomWindow phantom, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(phantom);
        cancellationToken.ThrowIfCancellationRequested();
        if (phantom.HandleValue is not { } handle) return Task.FromResult(false);
        try { return Task.FromResult(ShowWindow(new nint(handle), SwRestore)); }
        catch (Exception) { return Task.FromResult(false); }
    }

    public Task<bool> RelaunchAsync(PhantomWindow phantom, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(phantom);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(phantom.ExecutablePath)) return Task.FromResult(false);
        try
        {
            var startInfo = new ProcessStartInfo(phantom.ExecutablePath) { UseShellExecute = false };
            foreach (var argument in phantom.Arguments) startInfo.ArgumentList.Add(argument);
            Process.Start(startInfo);
            return Task.FromResult(true);
        }
        catch (Exception) { return Task.FromResult(false); }
    }

    public string? ReadTitle(long handleValue)
    {
        try
        {
            var length = NativeMethods.GetWindowTextLengthW(new nint(handleValue));
            if (length <= 0) return null;
            var builder = new StringBuilder(length + 1);
            return NativeMethods.GetWindowTextW(new nint(handleValue), builder, builder.Capacity) > 0 ? builder.ToString() : null;
        }
        catch (Exception) { return null; }
    }
}