namespace InfiniteDesktopComposer.Domain;

public enum SavedWindowState { Normal, Minimized, Maximized }
public enum ComposerMode { Normal, Panning, Inertia, Overview, Recovery }

/// <summary>Persistent window identity, layout and preferences. Contains no HWND or process ID.</summary>
public sealed record WindowPlacement
{
    public WindowPlacement(Guid id, Guid workspaceId, WindowMatchRule matchRule, VirtualRect bounds,
        SavedWindowState state = SavedWindowState.Normal, PinState? pinState = null,
        bool autoLaunch = true, LaunchProfile? launchProfile = null)
    {
        Id = Guard.Id(id, nameof(id));
        WorkspaceId = Guard.Id(workspaceId, nameof(workspaceId));
        ArgumentNullException.ThrowIfNull(matchRule);
        ArgumentNullException.ThrowIfNull(bounds);
        MatchRule = matchRule;
        Bounds = bounds;
        State = Guard.Defined(state, nameof(state));
        PinState = pinState;
        AutoLaunch = autoLaunch;
        LaunchProfile = launchProfile;
    }

    public Guid Id { get; }
    public Guid WorkspaceId { get; }
    public WindowMatchRule MatchRule { get; }
    public VirtualRect Bounds { get; }
    public SavedWindowState State { get; }
    public PinState? PinState { get; }
    public bool AutoLaunch { get; }
    public LaunchProfile? LaunchProfile { get; }

    /// <summary>Permission only; an infrastructure adapter must still validate the profile and handle process security.</summary>
    public bool CanAutoLaunch => AutoLaunch && LaunchProfile is { IsEnabled: true };

    public WindowPlacement Pin(PinState pinState)
    {
        ArgumentNullException.ThrowIfNull(pinState);
        return new(Id, WorkspaceId, MatchRule, Bounds, State, pinState, AutoLaunch, LaunchProfile);
    }

    /// <summary>The caller supplies a world position calculated by the later coordinate-transformation layer.</summary>
    public WindowPlacement Unpin(VirtualPoint worldPosition) => new(Id, WorkspaceId, MatchRule,
        new VirtualRect(worldPosition, Bounds.Size), State, null, AutoLaunch, LaunchProfile);

    public WindowPlacement Move(VirtualRect bounds) => new(Id, WorkspaceId, MatchRule, bounds, State, PinState, AutoLaunch, LaunchProfile);
    public WindowPlacement WithState(SavedWindowState state) => new(Id, WorkspaceId, MatchRule, Bounds, state, PinState, AutoLaunch, LaunchProfile);
    public WindowPlacement WithAutoLaunch(bool enabled) => new(Id, WorkspaceId, MatchRule, Bounds, State, PinState, enabled, LaunchProfile);
    public WindowPlacement WithLaunchProfile(LaunchProfile? profile) => new(Id, WorkspaceId, MatchRule, Bounds, State, PinState, AutoLaunch, profile);

    public WindowPlacement TransferTo(WorkspaceIdentity target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Id == WorkspaceId ? this : new(Id, target.Id, MatchRule, Bounds, State, null, AutoLaunch, LaunchProfile);
    }
}
