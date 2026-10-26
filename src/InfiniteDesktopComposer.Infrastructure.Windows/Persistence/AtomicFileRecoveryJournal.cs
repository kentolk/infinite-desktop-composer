using System.Text.Json;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

/// <summary>An exclusive, atomic recovery journal. A failed write never deletes the previous document.</summary>
public sealed class AtomicFileRecoveryJournal : IRecoveryJournal
{
    internal const int MaximumDocumentBytes = 16 * 1024 * 1024;
    private readonly string path;
    private readonly FileStream lease;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool disposed;

    public AtomicFileRecoveryJournal(string absolutePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        if (!Path.IsPathFullyQualified(absolutePath)) throw new ArgumentException("Journal path must be absolute.", nameof(absolutePath));
        path = Path.GetFullPath(absolutePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        lease = new FileStream(path + ".lease", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public async Task<JournalReadResult> ReadAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!File.Exists(path)) return new(JournalReadKind.Missing, null);
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > MaximumDocumentBytes) throw new InvalidDataException("Recovery document exceeds size limit.");
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (json.RootElement.GetProperty("SchemaVersion").GetInt32() != 1)
                    return new(JournalReadKind.UnsupportedVersion, null, "Unsupported recovery schema; management is blocked.");
                return new(JournalReadKind.Valid, Decode(json.RootElement));
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { return new(JournalReadKind.Unreadable, null, error.Message); }
        }
        finally { gate.Release(); }
    }

    public async Task WriteAsync(RecoveryDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        // Encode primitives only and roundtrip the strict reader before touching the destination.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions { WriteIndented = true });
        if (bytes.Length > MaximumDocumentBytes) throw new InvalidDataException("Recovery document exceeds size limit.");
        using (var validation = JsonDocument.Parse(bytes)) _ = Decode(validation.RootElement);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            temporary = null;
        }
        finally
        {
            if (temporary is not null) { try { File.Delete(temporary); } catch (IOException) { } }
            gate.Release();
        }
    }

    internal static RecoveryDocument Decode(JsonElement root)
    {
        if (root.GetProperty("SchemaVersion").GetInt32() != 1) throw new InvalidDataException("Unsupported recovery schema.");
        var session = Id(root, "SessionId");
        var workspace = Id(root, "WorkspaceId");
        var created = root.GetProperty("CreatedUtc").GetDateTimeOffset();
        if (created == default) throw new InvalidDataException("Missing creation timestamp.");
        var camera = root.GetProperty("OriginalCamera");
        var point = camera.GetProperty("Position");
        var original = new CameraState(new VirtualPoint(point.GetProperty("X").GetDouble(), point.GetProperty("Y").GetDouble()), camera.GetProperty("Zoom").GetDouble());
        var ids = new HashSet<Guid>();
        var lifetimes = new HashSet<Guid>();
        var entries = new List<RecoveryEntry>();
        foreach (var item in root.GetProperty("PendingEntries").EnumerateArray())
        {
            if (entries.Count >= 10000) throw new InvalidDataException("Too many recovery entries.");
            var windowId = Id(item, "WindowId");
            var identity = item.GetProperty("Identity");
            var lifetime = Id(identity, "LifetimeId");
            if (!ids.Add(windowId) || !lifetimes.Add(lifetime)) throw new InvalidDataException("Duplicate recovery identity.");
            var handle = identity.GetProperty("HandleValue").GetInt64();
            var pid = identity.GetProperty("ProcessId").GetInt32();
            var start = identity.GetProperty("ProcessCreationFileTimeUtc").GetInt64();
            var thread = identity.GetProperty("ThreadId").GetUInt32();
            if (handle == 0 || pid <= 0 || start <= 0 || thread == 0) throw new InvalidDataException("Invalid native lifetime identity.");
            var executable = Text(identity, "ExecutablePath");
            if (!Path.IsPathFullyQualified(executable)) throw new InvalidDataException("Executable path must be absolute.");
            var native = new NativeWindowIdentity(lifetime, handle, pid, start, thread, executable, Text(identity, "ClassName"));
            var placement = item.GetProperty("OriginalPlacement");
            var show = placement.GetProperty("ShowCommand").GetUInt32();
            if (show is not (1 or 2 or 3)) throw new InvalidDataException("Only visible normal/minimized/maximized placement states are recoverable.");
            var raw = new NativePlacementState(placement.GetProperty("Flags").GetUInt32(), show,
                placement.GetProperty("MinX").GetInt32(), placement.GetProperty("MinY").GetInt32(),
                placement.GetProperty("MaxX").GetInt32(), placement.GetProperty("MaxY").GetInt32(), Rect(placement.GetProperty("NormalWorkspaceBounds")));
            var state = (SavedWindowState)item.GetProperty("OriginalState").GetInt32();
            if (!Enum.IsDefined(state)) throw new InvalidDataException("Invalid saved state.");
            if (show != (state switch { SavedWindowState.Normal => 1u, SavedWindowState.Minimized => 2u, SavedWindowState.Maximized => 3u, _ => 0u }))
                throw new InvalidDataException("Saved placement and logical window states disagree.");
            entries.Add(new(windowId, native, Rect(item.GetProperty("OriginalScreenBounds")), raw, state));
        }
        return new(1, session, workspace, created, original, entries.AsReadOnly());
    }
    private static Guid Id(JsonElement value, string key) => value.GetProperty(key).GetGuid() is var id && id != Guid.Empty ? id : throw new InvalidDataException("Empty identity.");
    private static string Text(JsonElement value, string key) => value.GetProperty(key).GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : throw new InvalidDataException("Empty " + key);
    private static PixelRect Rect(JsonElement value)
    {
        var rect = new PixelRect(value.GetProperty("Left").GetInt32(), value.GetProperty("Top").GetInt32(), value.GetProperty("Right").GetInt32(), value.GetProperty("Bottom").GetInt32());
        return rect.IsUsable ? rect : throw new InvalidDataException("Invalid recovery rectangle.");
    }
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { if (!disposed) { disposed = true; lease.Dispose(); } }
        finally { gate.Release(); }
    }
}
