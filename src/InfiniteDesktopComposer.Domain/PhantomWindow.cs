namespace InfiniteDesktopComposer.Domain;

/// <summary>Why a phantom exists: the tracked window was minimized or closed.</summary>
public enum PhantomKind { Minimized, Closed }

/// <summary>
/// A lightweight live placeholder for a tracked window that was minimized or closed.
/// Phantoms live only in the live canvas state; they are never part of a saved preset.
/// Bounds are world (canvas) coordinates, so a phantom tracks its origin across pans.
/// </summary>
public sealed record PhantomWindow
{
    public PhantomWindow(Guid id, Guid originWindowId, string title, PhantomKind kind, VirtualRect bounds,
        string? executablePath = null, IReadOnlyList<string>? arguments = null,
        long? handleValue = null, int? processId = null, string? monitorKey = null)
    {
        Id = Guard.Id(id, nameof(id));
        OriginWindowId = Guard.Id(originWindowId, nameof(originWindowId));
        Title = title ?? string.Empty;
        Kind = Guard.Defined(kind, nameof(kind));
        ArgumentNullException.ThrowIfNull(bounds);
        Bounds = bounds;
        ExecutablePath = Guard.OptionalText(executablePath, nameof(executablePath));
        var copy = arguments?.ToArray() ?? [];
        if (copy.Any(argument => argument is null)) throw new ArgumentException("An argument cannot be null.", nameof(arguments));
        Arguments = Array.AsReadOnly(copy);
        HandleValue = handleValue is > 0 ? handleValue : null;
        ProcessId = processId is > 0 ? processId : null;
        MonitorKey = Guard.OptionalText(monitorKey, nameof(monitorKey));
        CreatedUtc = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; }
    /// <summary>The managed placement identity this phantom stands in for.</summary>
    public Guid OriginWindowId { get; }
    /// <summary>Window title when known; may be empty for titleless windows.</summary>
    public string Title { get; }
    public PhantomKind Kind { get; }
    /// <summary>Exact canvas (world) rectangle the origin occupied.</summary>
    public VirtualRect Bounds { get; }
    /// <summary>Executable path for relaunching a closed window; null when unknown.</summary>
    public string? ExecutablePath { get; }
    /// <summary>Argument tokens for relaunching a closed window.</summary>
    public IReadOnlyList<string> Arguments { get; }
    /// <summary>Native HWND of a minimized origin, used for ShowWindow restore.</summary>
    public long? HandleValue { get; }
    public int? ProcessId { get; }
    /// <summary>Stable identity of the monitor that hosted the origin, when known.</summary>
    public string? MonitorKey { get; }
    public DateTimeOffset CreatedUtc { get; }

    /// <summary>A display label: the title when present, otherwise the executable name, otherwise a placeholder.</summary>
    public string DisplayLabel => !string.IsNullOrWhiteSpace(Title) ? Title
        : !string.IsNullOrWhiteSpace(ExecutablePath) ? Path.GetFileNameWithoutExtension(ExecutablePath)
        : "Окно";
}