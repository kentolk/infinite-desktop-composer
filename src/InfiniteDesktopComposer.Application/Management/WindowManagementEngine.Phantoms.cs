using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

public sealed partial class WindowManagementEngine
{
    private readonly PhantomRegistry phantoms = new();
    private IPhantomActivationService? phantomActivation;
    private IWindowTitleSource? windowTitles;

    /// <summary>The live phantom set; ephemeral canvas state that is never persisted or preset-bound.</summary>
    public PhantomRegistry Phantoms => phantoms;

    /// <summary>Records a Minimized phantom for a tracked window observed in the minimized state.</summary>
    private void RecordPhantomMinimized(WindowPlacement placement, NativeWindowIdentity identity)
    {
        var title = windowTitles?.ReadTitle(identity.HandleValue) ?? string.Empty;
        var phantom = new PhantomWindow(Guid.NewGuid(), placement.Id, title, PhantomKind.Minimized,
            placement.Bounds, identity.ExecutablePath, placement.LaunchProfile?.Arguments,
            identity.HandleValue, identity.ProcessId);
        phantoms.TryAdd(phantom);
    }

    /// <summary>Records a Closed phantom for a tracked window whose binding was dropped because it is gone.</summary>
    private void RecordPhantomClosed(WindowPlacement placement, NativeWindowIdentity identity)
    {
        var phantom = new PhantomWindow(Guid.NewGuid(), placement.Id, string.Empty, PhantomKind.Closed,
            placement.Bounds, identity.ExecutablePath, placement.LaunchProfile?.Arguments, null, null);
        phantoms.TryAdd(phantom);
    }

    /// <summary>A visible origin no longer needs its minimized placeholder; closed phantoms retire via activation or dismissal.</summary>
    private void CleanupPhantomOnVisible(Guid originWindowId) => phantoms.RemoveOrigin(originWindowId);

    /// <summary>Enter activation: restore a minimized origin or relaunch a closed one, retiring the phantom on success.</summary>
    public async Task<bool> ActivatePhantomAsync(Guid phantomId, CancellationToken cancellationToken = default)
    {
        var phantom = phantoms.Find(phantomId);
        var activation = phantomActivation;
        if (phantom is null || activation is null) return false;
        var success = phantom.Kind == PhantomKind.Minimized
            ? await activation.RestoreAsync(phantom, cancellationToken).ConfigureAwait(false)
            : await activation.RelaunchAsync(phantom, cancellationToken).ConfigureAwait(false);
        if (success) phantoms.Remove(phantomId);
        return success;
    }

    /// <summary>Dismissal removes the phantom and discards its launch/restore metadata without launching anything.</summary>
    public void DismissPhantom(Guid phantomId) => phantoms.Remove(phantomId);
}