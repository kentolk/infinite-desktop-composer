using System.Diagnostics;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;

namespace InfiniteDesktopComposer.Windows.Tests;

/// <summary>Buffered test evidence: no file I/O or extra native observation in the movement path.</summary>
internal sealed class MovementTracePlatform : IWindowMotionPlatform, IWindowLifetimeVerifier, IDisposable
{
    private readonly WindowsWindowMotionPlatform inner;
    private readonly object gate = new();
    private readonly List<object> events = [];
    private Action? detach;
    internal string TracePath { get; }

    internal MovementTracePlatform(WindowsWindowMotionPlatform inner, string name)
    {
        this.inner = inner;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "InfiniteDesktopComposer.sln"))) root = root.Parent;
        var directory = Path.Combine(root?.FullName ?? AppContext.BaseDirectory, "artifacts", "phase9", "movement-traces");
        Directory.CreateDirectory(directory);
        TracePath = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{name}-{Guid.NewGuid():N}.jsonl");
        Record("Start", new { name, Stopwatch.Frequency, ProcessId = Environment.ProcessId });
    }

    internal void Attach(ComposerStateStore store, WindowManagementEngine engine)
    {
        void StoreChanged(object? sender, ComposerSnapshot value) => Record("StoreChanged", value);
        void EngineChanged(object? sender, ManagementSnapshot value) => Record("EngineChanged", value);
        store.Changed += StoreChanged;
        engine.Changed += EngineChanged;
        detach = () => { store.Changed -= StoreChanged; engine.Changed -= EngineChanged; };
        Record("InitialStore", store.Snapshot);
        Record("InitialEngine", engine.Snapshot);
    }

    internal void Record(string kind, object? data = null)
    {
        lock (gate) events.Add(new { Tick = Stopwatch.GetTimestamp(), Thread = Environment.CurrentManagedThreadId, Kind = kind, Data = data });
    }

    public CaptureResult Capture(WindowSelection selection)
    {
        Record("CaptureRequest", selection);
        var result = inner.Capture(selection); Record("CaptureResult", result); return result;
    }
    public CaptureResult Observe(NativeWindowIdentity identity)
    {
        Record("ObserveRequest", new { identity.HandleValue });
        var result = inner.Observe(identity); Record("ObserveResult", result); return result;
    }
    public DesktopTopology ReadTopology()
    {
        Record("TopologyRequest");
        var result = inner.ReadTopology(); Record("TopologyResult", result); return result;
    }
    public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken)
    {
        Record("MoveBatchRequest", moves.ToArray());
        var result = inner.MoveBatch(moves, cancellationToken); Record("MoveBatchResult", result); return result;
    }
    public MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup)
    {
        Record("RestoreRequest", new { entry, topology, startup });
        var result = inner.Restore(entry, topology, startup); Record("RestoreResult", result); return result;
    }
    public void ReleaseIdentity(NativeWindowIdentity identity)
    {
        Record("ReleaseIdentity", new { identity.HandleValue }); inner.ReleaseIdentity(identity);
    }
    public bool IsLifetimeClosed(NativeWindowIdentity identity)
    {
        var result = inner.IsLifetimeClosed(identity); Record("IsLifetimeClosed", new { identity.HandleValue, result }); return result;
    }
    public void Dispose()
    {
        detach?.Invoke();
        Record("Complete");
        lock (gate) File.WriteAllLines(TracePath, events.Select(value => JsonSerializer.Serialize(value)));
    }
}
