namespace InfiniteDesktopComposer.Application;

/// <summary>Runtime observation only. RuntimeId, HWND and PID must never be used as persisted matching criteria.</summary>
public sealed record RuntimeWindow
{
    public RuntimeWindow(Guid runtimeId, nint handle, int processId, string processName,
        string? executablePath = null, string? windowClass = null, string title = "", string? additionalIdentity = null, bool isTitleKnown = true)
    {
        RuntimeId = ContractGuard.Id(runtimeId, nameof(runtimeId));
        if (handle == nint.Zero) throw new ArgumentOutOfRangeException(nameof(handle));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        Handle = handle;
        ProcessId = processId;
        ProcessName = ContractGuard.Text(processName, nameof(processName));
        ExecutablePath = ContractGuard.OptionalText(executablePath, nameof(executablePath));
        WindowClass = ContractGuard.OptionalText(windowClass, nameof(windowClass));
        ArgumentNullException.ThrowIfNull(title);
        Title = title;
        IsTitleKnown = isTitleKnown;
        AdditionalIdentity = ContractGuard.OptionalText(additionalIdentity, nameof(additionalIdentity));
    }

    public Guid RuntimeId { get; }
    public nint Handle { get; }
    public int ProcessId { get; }
    public string ProcessName { get; }
    public string? ExecutablePath { get; }
    public string? WindowClass { get; }
    public string Title { get; }
    public bool IsTitleKnown { get; }
    public string? AdditionalIdentity { get; }
}
