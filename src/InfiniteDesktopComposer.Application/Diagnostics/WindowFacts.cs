namespace InfiniteDesktopComposer.Application.Diagnostics;

public enum WindowAccess { Accessible, Restricted, Unavailable }
public enum ProtectionState { None, Protected, Unknown }

/// <summary>Raw, possibly incomplete observations. Construction does not assert a live or movable HWND.</summary>
public sealed record WindowFacts(nint Handle, int ProcessId, string ProcessName, string Title, string ClassName)
{
    public string? ExecutablePath { get; init; }
    public PixelRect? Bounds { get; init; }
    public PixelRect? FrameBounds { get; init; }
    public uint Dpi { get; init; }
    public nint OwnerHandle { get; init; }
    public long Style { get; init; }
    public long ExtendedStyle { get; init; }
    public bool IsVisible { get; init; }
    public bool? IsCloaked { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsMinimized { get; init; }
    public bool IsMaximized { get; init; }
    public bool IsSystemWindow { get; init; }
    public WindowAccess Access { get; init; } = WindowAccess.Unavailable;
    public ProtectionState ProcessProtection { get; init; } = ProtectionState.Unknown;
    public ProtectionState CaptureProtection { get; init; } = ProtectionState.Unknown;
    public bool? HasHigherIntegrity { get; init; }
}
