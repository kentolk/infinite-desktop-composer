namespace InfiniteDesktopComposer.Domain;

/// <summary>
/// Independent per-monitor camera state. Every physical monitor owns a (position, zoom) view
/// into the shared world plane; a monitor without an entry uses <see cref="Fallback"/>.
/// The world-to-screen transform for a monitor is <c>screen = (world - position) * zoom</c>,
/// identical to the historical single-camera formula, so each monitor is simply an independent viewport.
/// </summary>
public sealed class PerMonitorCamera
{
    private readonly Dictionary<string, CameraState> cameras;

    /// <summary>An empty map whose fallback is the normal 1:1 camera at the origin.</summary>
    public static PerMonitorCamera Default { get; } = new(new CameraState(new VirtualPoint(0, 0), 1));

    public PerMonitorCamera(CameraState fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        Fallback = fallback;
        cameras = new Dictionary<string, CameraState>(StringComparer.Ordinal);
    }

    private PerMonitorCamera(Dictionary<string, CameraState> cameras, CameraState fallback)
    {
        this.cameras = cameras;
        Fallback = fallback;
    }

    /// <summary>A single camera expressed as a per-monitor map; kept for interop with the historical model.</summary>
    public static implicit operator PerMonitorCamera(CameraState camera) => new(camera);

    public CameraState Fallback { get; }

    /// <summary>Cameras explicitly stored per monitor key. A missing key resolves to <see cref="Fallback"/>.</summary>
    public IReadOnlyDictionary<string, CameraState> Entries => cameras;

    public CameraState this[string monitorKey] =>
        cameras.TryGetValue(monitorKey, out var camera) ? camera : Fallback;

    public PerMonitorCamera With(string monitorKey, CameraState camera)
    {
        Guard.Text(monitorKey, nameof(monitorKey));
        ArgumentNullException.ThrowIfNull(camera);
        var copy = new Dictionary<string, CameraState>(cameras, StringComparer.Ordinal) { [monitorKey] = camera };
        return new PerMonitorCamera(copy, Fallback);
    }

    public PerMonitorCamera Without(string monitorKey)
    {
        if (monitorKey is null || !cameras.ContainsKey(monitorKey)) return this;
        var copy = new Dictionary<string, CameraState>(cameras, StringComparer.Ordinal);
        copy.Remove(monitorKey);
        return new PerMonitorCamera(copy, Fallback);
    }

    public PerMonitorCamera WithFallback(CameraState fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        return fallback == Fallback ? this : new PerMonitorCamera(new Dictionary<string, CameraState>(cameras, StringComparer.Ordinal), fallback);
    }

    /// <summary>Whole-desktop reset: every stored monitor entry and the fallback become the same camera.</summary>
    public PerMonitorCamera WithAllMonitors(CameraState camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var copy = new Dictionary<string, CameraState>(cameras.Count, StringComparer.Ordinal);
        foreach (var entry in cameras) copy[entry.Key] = camera;
        return new PerMonitorCamera(copy, camera);
    }

    public bool Equals(PerMonitorCamera? other) => other is not null &&
        Fallback == other.Fallback && cameras.Count == other.cameras.Count &&
        cameras.All(entry => other.cameras.TryGetValue(entry.Key, out var camera) && camera == entry.Value);

    public override bool Equals(object? obj) => Equals(obj as PerMonitorCamera);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Fallback);
        foreach (var entry in cameras.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            hash.Add(entry.Key, StringComparer.Ordinal);
            hash.Add(entry.Value);
        }
        return hash.ToHashCode();
    }

    public static bool operator ==(PerMonitorCamera? left, PerMonitorCamera? right) => left is null ? right is null : left.Equals(right);
    public static bool operator !=(PerMonitorCamera? left, PerMonitorCamera? right) => !(left == right);

    public override string ToString() =>
        cameras.Count == 0 ? $"fallback={Fallback}" : string.Join(", ", cameras.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")) + $", fallback={Fallback}";
}