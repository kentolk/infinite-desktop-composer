using System.Text.RegularExpressions;

namespace InfiniteDesktopComposer.Domain;

/// <summary>Persistent matching criteria, without runtime handles or PID. Higher priority is evaluated first.</summary>
public sealed record WindowMatchRule
{
    public WindowMatchRule(string processName, string? executablePath = null, string? windowClass = null,
        string? titlePattern = null, int priority = 0, string? additionalIdentity = null)
    {
        ProcessName = Guard.Text(processName, nameof(processName));
        ExecutablePath = Guard.OptionalText(executablePath, nameof(executablePath));
        WindowClass = Guard.OptionalText(windowClass, nameof(windowClass));
        TitlePattern = Guard.OptionalText(titlePattern, nameof(titlePattern));
        if (titlePattern is not null)
        {
            // Validate syntax only. A future matcher must use a finite timeout when evaluating titles.
            _ = new Regex(titlePattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        Priority = priority;
        AdditionalIdentity = Guard.OptionalText(additionalIdentity, nameof(additionalIdentity));
    }

    public string ProcessName { get; }
    public string? ExecutablePath { get; }
    public string? WindowClass { get; }
    public string? TitlePattern { get; }
    public int Priority { get; }
    public string? AdditionalIdentity { get; }
}
