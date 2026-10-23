namespace InfiniteDesktopComposer.Domain;

/// <summary>User-configured launch input. Enabling is permission, not proof of file existence or executable trust.</summary>
public sealed class LaunchProfile
{
    public LaunchProfile(Guid id, string executablePath, IEnumerable<string>? arguments = null,
        string? workingDirectory = null, bool isEnabled = false)
    {
        Id = Guard.Id(id, nameof(id));
        ExecutablePath = Guard.Text(executablePath, nameof(executablePath));
        WorkingDirectory = Guard.OptionalText(workingDirectory, nameof(workingDirectory));
        IsEnabled = isEnabled;
        var snapshot = arguments?.ToArray() ?? [];
        if (snapshot.Any(argument => argument is null))
            throw new ArgumentException("An argument cannot be null.", nameof(arguments));
        Arguments = Array.AsReadOnly(snapshot);
    }

    public Guid Id { get; }
    public string ExecutablePath { get; }
    /// <summary>Argument tokens, to be passed without constructing a command shell string.</summary>
    public IReadOnlyList<string> Arguments { get; }
    public string? WorkingDirectory { get; }
    public bool IsEnabled { get; }
}
