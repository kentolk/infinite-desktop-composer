using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Persistence;

public sealed record SavedMonitorPin
{
    public SavedMonitorPin(Guid windowId, MonitorPinAnchor anchor, bool suspended)
    {
        WindowId = ContractGuard.Id(windowId, nameof(windowId));
        ArgumentNullException.ThrowIfNull(anchor);
        if (string.IsNullOrWhiteSpace(anchor.MonitorId) || !anchor.RelativeBounds.IsUsable)
            throw new ArgumentException("A saved monitor return requires a stable monitor and usable bounds.", nameof(anchor));
        Anchor = anchor;
        Suspended = suspended;
    }
    public Guid WindowId { get; }
    public MonitorPinAnchor Anchor { get; }
    public bool Suspended { get; }
}

/// <summary>Saved intent is independent of live HWND availability and temporary controller modes.</summary>
public sealed class WorkspaceDefinition
{
    public WorkspaceDefinition(WorkspaceSession session, IEnumerable<SavedMonitorPin>? monitorPins = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session.WithMode(ComposerMode.Normal);
        var pins = monitorPins?.ToArray() ?? [];
        if (pins.Any(pin => pin is null) || pins.Select(pin => pin.WindowId).Distinct().Count() != pins.Length)
            throw new ArgumentException("Saved monitor pins must have unique window identities.", nameof(monitorPins));
        foreach (var pin in pins)
        {
            var window = Session.Windows.SingleOrDefault(window => window.Id == pin.WindowId)
                ?? throw new ArgumentException("A saved monitor pin must belong to the saved workspace.", nameof(monitorPins));
            if (pin.Suspended ? window.PinState is not null : window.PinState is null ||
                window.PinState.MonitorId is { } monitor && !StringComparer.Ordinal.Equals(monitor, pin.Anchor.MonitorId))
                throw new ArgumentException("Saved pin and monitor return state disagree.", nameof(monitorPins));
        }
        MonitorPins = Array.AsReadOnly(pins);
    }
    public WorkspaceSession Session { get; }
    public IReadOnlyList<SavedMonitorPin> MonitorPins { get; }
}

public sealed record SavedLayout
{
    public SavedLayout(Guid id, string name, WorkspaceDefinition definition, DateTimeOffset savedUtc)
    {
        Id = ContractGuard.Id(id, nameof(id));
        Name = ContractGuard.Text(name, nameof(name));
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        if (savedUtc == default) throw new ArgumentException("A saved layout requires a timestamp.", nameof(savedUtc));
        SavedUtc = savedUtc;
    }
    public Guid Id { get; }
    public string Name { get; }
    public WorkspaceDefinition Definition { get; }
    public DateTimeOffset SavedUtc { get; }
}

public sealed record WorkspaceUserSettings
{
    public WorkspaceUserSettings(EmergencyHotkey hotkey, LaunchPolicy launchPolicy, bool autoRestoreLastActive = true, DesktopPreferences? desktop = null)
    {
        Hotkey = hotkey ?? throw new ArgumentNullException(nameof(hotkey));
        LaunchPolicy = launchPolicy ?? throw new ArgumentNullException(nameof(launchPolicy));
        AutoRestoreLastActive = autoRestoreLastActive;
        Desktop = desktop ?? DesktopPreferences.Default;
    }
    public EmergencyHotkey Hotkey { get; }
    public LaunchPolicy LaunchPolicy { get; }
    public bool AutoRestoreLastActive { get; }
    public DesktopPreferences Desktop { get; }
    public static WorkspaceUserSettings Default { get; } = new(EmergencyHotkey.Default,
        new(1, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(10)));
}

public interface IWorkspacePersistence : IWorkspaceManager
{
    Task<WorkspaceDefinition> LoadDefinitionAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken);
    Task SaveDefinitionAsync(WorkspaceDefinition definition, bool activate, CancellationToken cancellationToken);
    Task<IReadOnlyList<SavedLayout>> ListLayoutsAsync(Guid workspaceId, CancellationToken cancellationToken);
    Task<SavedLayout?> GetLayoutAsync(Guid layoutId, CancellationToken cancellationToken);
    Task SaveLayoutAsync(SavedLayout layout, CancellationToken cancellationToken);
    Task<WorkspaceUserSettings> GetSettingsAsync(CancellationToken cancellationToken);
    Task SaveSettingsAsync(WorkspaceUserSettings settings, CancellationToken cancellationToken);
}
