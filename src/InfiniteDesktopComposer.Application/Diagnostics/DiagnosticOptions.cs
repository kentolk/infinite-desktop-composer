namespace InfiniteDesktopComposer.Application.Diagnostics;

public sealed class DiagnosticOptions
{
    public DiagnosticOptions(int ownProcessId, IEnumerable<string>? excludedProcessNames = null,
        IEnumerable<string>? excludedClassNames = null)
    {
        OwnProcessId = ownProcessId;
        ExcludedProcessNames = Array.AsReadOnly(excludedProcessNames?.ToArray() ?? []);
        ExcludedClassNames = Array.AsReadOnly(excludedClassNames?.ToArray() ?? []);
    }

    public int OwnProcessId { get; }
    public IReadOnlyList<string> ExcludedProcessNames { get; }
    public IReadOnlyList<string> ExcludedClassNames { get; }
}
