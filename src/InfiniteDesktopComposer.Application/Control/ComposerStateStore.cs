using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Control;

public sealed class ComposerStateStore
{
    private ComposerSnapshot snapshot;
    public ComposerStateStore(WorkspaceSession initialSession)
    {
        ArgumentNullException.ThrowIfNull(initialSession);
        snapshot = new(0, initialSession.WithMode(ComposerMode.Normal), null, null, null);
    }
    public ComposerSnapshot Snapshot => Volatile.Read(ref snapshot);
    public event EventHandler<ComposerSnapshot>? Changed;
    internal void Commit(ComposerSnapshot value) => Volatile.Write(ref snapshot, value);

    // Publication can be reordered by reentrant Dispatch. Consumers asynchronously applying
    // snapshots must discard Versions older than their last applied Version.
    internal void Publish(ComposerSnapshot value)
    {
        if (Changed is not { } observers) return;
        foreach (EventHandler<ComposerSnapshot> observer in observers.GetInvocationList())
        {
            try { observer(this, value); }
            catch (Exception) { /* A diagnostic observer cannot roll back committed runtime state. */ }
        }
    }
}
