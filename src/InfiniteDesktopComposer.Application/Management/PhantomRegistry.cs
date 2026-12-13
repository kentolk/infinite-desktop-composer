using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

/// <summary>
/// The live set of phantom windows, keyed by their origin managed window. At most one phantom
/// exists per origin at a time; dismissing or activating it removes the entry so a later
/// minimize/close creates a fresh phantom. This state is ephemeral and never persisted.
/// </summary>
public sealed class PhantomRegistry
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, PhantomWindow> byOrigin = [];

    /// <summary>Raised after any mutation. Observers run on the mutating thread; view code must marshal.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<PhantomWindow> Active
    {
        get { lock (gate) return byOrigin.Values.OrderBy(p => p.OriginWindowId).ThenBy(p => p.CreatedUtc).ToArray(); }
    }

    public int Count { get { lock (gate) return byOrigin.Count; } }

    /// <summary>Adds a phantom unless its origin already has one. Returns false when the origin is occupied.</summary>
    public bool TryAdd(PhantomWindow phantom)
    {
        ArgumentNullException.ThrowIfNull(phantom);
        lock (gate)
        {
            if (byOrigin.ContainsKey(phantom.OriginWindowId)) return false;
            byOrigin[phantom.OriginWindowId] = phantom;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Removes the phantom for an origin window. Returns false when none exists.</summary>
    public bool RemoveOrigin(Guid originWindowId)
    {
        bool removed;
        lock (gate) removed = byOrigin.Remove(originWindowId);
        if (removed) Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    /// <summary>Removes the phantom with a specific identity. Returns false when none exists.</summary>
    public bool Remove(Guid phantomId)
    {
        Guid origin;
        lock (gate)
        {
            var match = byOrigin.Values.FirstOrDefault(p => p.Id == phantomId);
            if (match is null) return false;
            origin = match.OriginWindowId;
            byOrigin.Remove(origin);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public PhantomWindow? Find(Guid phantomId)
    {
        lock (gate) return byOrigin.Values.FirstOrDefault(p => p.Id == phantomId);
    }

    public PhantomWindow? FindOrigin(Guid originWindowId)
    {
        lock (gate) return byOrigin.TryGetValue(originWindowId, out var phantom) ? phantom : null;
    }

    public void Clear()
    {
        lock (gate) byOrigin.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}