using InfiniteDesktopComposer.Application.Control;

namespace InfiniteDesktopComposer.Diagnostics;

/// <summary>Latest-wins handoff with at most one outstanding asynchronous UI drain.</summary>
internal sealed class SnapshotRenderQueue(Action<Action> schedule, Action<ComposerSnapshot> render)
{
    private ComposerSnapshot? _latest;
    private int _pending;
    private int _stopped;

    public void Publish(ComposerSnapshot snapshot)
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        while (true)
        {
            var previous = Volatile.Read(ref _latest);
            if (previous is not null && previous.Version >= snapshot.Version) return;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _latest, snapshot, previous), previous)) break;
        }
        ScheduleIfNeeded();
    }

    public void Stop()
    {
        Interlocked.Exchange(ref _stopped, 1);
        Interlocked.Exchange(ref _latest, null);
    }

    private void ScheduleIfNeeded()
    {
        if (Volatile.Read(ref _stopped) != 0 || Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return;
        try { schedule(Drain); }
        catch
        {
            // A dispatcher which has shut down cannot render any further state.
            Stop();
            Interlocked.Exchange(ref _pending, 0);
        }
    }

    private void Drain()
    {
        try
        {
            var snapshot = Interlocked.Exchange(ref _latest, null);
            if (Volatile.Read(ref _stopped) == 0 && snapshot is not null) render(snapshot);
        }
        finally
        {
            Interlocked.Exchange(ref _pending, 0);
            // Publication before this reset sees an outstanding drain; publication
            // after it can schedule one. The recheck covers the former race.
            if (Volatile.Read(ref _latest) is not null) ScheduleIfNeeded();
        }
    }
}
