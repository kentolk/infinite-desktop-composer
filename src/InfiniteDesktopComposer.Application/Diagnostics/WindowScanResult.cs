namespace InfiniteDesktopComposer.Application.Diagnostics;

public sealed record WindowDiagnostic(WindowFacts Facts, WindowDecision Decision);

/// <summary>Handle and DeviceName are runtime identities. Persistent identity may be unavailable.</summary>
public sealed record MonitorDiagnostic(nint Handle, string DeviceName, PixelRect Bounds,
    PixelRect WorkArea, bool IsPrimary, string? PersistentDeviceId = null, uint? EffectiveDpiX = null, uint? EffectiveDpiY = null);

public sealed record ProbeFailure(nint? Handle, string Operation, int? NativeError, string Message);

public sealed class WindowScanResult
{
    public WindowScanResult(IEnumerable<WindowDiagnostic> windows, IEnumerable<MonitorDiagnostic> monitors,
        IEnumerable<ProbeFailure> failures)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(failures);
        Windows = Array.AsReadOnly(windows.ToArray());
        Monitors = Array.AsReadOnly(monitors.ToArray());
        Failures = Array.AsReadOnly(failures.ToArray());
    }

    public IReadOnlyList<WindowDiagnostic> Windows { get; }
    public IReadOnlyList<MonitorDiagnostic> Monitors { get; }
    public IReadOnlyList<ProbeFailure> Failures { get; }
}
