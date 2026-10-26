using InfiniteDesktopComposer.Application.Persistence;
using Microsoft.Win32;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Desktop;

/// <summary>Owns one per-user Run value. Construction and reads never reconcile or write settings.</summary>
public sealed class WindowsUserAutostartService : IAutostartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "InfiniteDesktopComposer";
    private readonly RegistryKey root;
    private readonly string subkey;
    private readonly string command;

    public WindowsUserAutostartService(string executablePath) : this(executablePath, Registry.CurrentUser, RunKey) { }

    // Tests use their own key; neither test code nor constructor writes the real Run key.
    internal WindowsUserAutostartService(string executablePath, RegistryKey root, string subkey)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath) ||
            executablePath.Contains('"') || executablePath.Any(char.IsControl))
            throw new ArgumentException("Autostart requires a fully qualified executable path without quotes or control characters.", nameof(executablePath));
        this.root = root ?? throw new ArgumentNullException(nameof(root));
        this.subkey = string.IsNullOrWhiteSpace(subkey) ? throw new ArgumentException("A registry subkey is required.", nameof(subkey)) : subkey;
        command = "\"" + executablePath + "\"";
    }

    public bool IsEnabled
    {
        get
        {
            using var key = root.OpenSubKey(subkey, writable: false);
            return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
                StringComparer.OrdinalIgnoreCase.Equals(value, command);
        }
    }

    public bool HasRegistration
    {
        get
        {
            using var key = root.OpenSubKey(subkey, writable: false);
            return key?.GetValueNames().Contains(ValueName, StringComparer.OrdinalIgnoreCase) == true;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            using var key = root.CreateSubKey(subkey, writable: true)
                ?? throw new IOException("Could not open the per-user autostart key.");
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else
        {
            using var key = root.OpenSubKey(subkey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
