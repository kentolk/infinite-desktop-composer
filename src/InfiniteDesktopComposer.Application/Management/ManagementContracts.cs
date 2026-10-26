using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;

namespace InfiniteDesktopComposer.Application.Management;

internal static class ManagementValidation
{
    public static Guid Id(Guid value) => value != Guid.Empty ? value : throw new ArgumentException("Empty identity.");
    public static string Text(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 32768 ? value : throw new ArgumentException("Invalid text.");
    public static PixelRect Rect(PixelRect value) => value.IsUsable ? value : throw new ArgumentException("Invalid rectangle.");
    public static T Defined<T>(T value) where T : struct, Enum => Enum.IsDefined(value) ? value : throw new ArgumentException("Unknown enum value.");
}
public sealed record NativeWindowIdentity
{
    public NativeWindowIdentity(Guid LifetimeId, long HandleValue, int ProcessId, long ProcessCreationFileTimeUtc, uint ThreadId, string ExecutablePath, string ClassName)
    {
        this.LifetimeId = ManagementValidation.Id(LifetimeId);
        if (HandleValue == 0 || ProcessId <= 0 || ProcessCreationFileTimeUtc <= 0 || ThreadId == 0) throw new ArgumentException("Incomplete native identity.");
        this.HandleValue = HandleValue; this.ProcessId = ProcessId; this.ProcessCreationFileTimeUtc = ProcessCreationFileTimeUtc; this.ThreadId = ThreadId;
        this.ExecutablePath = ManagementValidation.Text(ExecutablePath); this.ClassName = ManagementValidation.Text(ClassName);
    }
    public Guid LifetimeId { get; }
    public long HandleValue { get; }
    public int ProcessId { get; }
    public long ProcessCreationFileTimeUtc { get; }
    public uint ThreadId { get; }
    public string ExecutablePath { get; }
    public string ClassName { get; }
}
public sealed record NativePlacementState
{
    public NativePlacementState(uint Flags, uint ShowCommand, int MinX, int MinY, int MaxX, int MaxY, PixelRect NormalWorkspaceBounds)
    {
        if ((Flags & ~7u) != 0 || ShowCommand is not (1 or 2 or 3)) throw new ArgumentException("Invalid placement flags/state.");
        this.Flags = Flags; this.ShowCommand = ShowCommand; this.MinX = MinX; this.MinY = MinY; this.MaxX = MaxX; this.MaxY = MaxY;
        this.NormalWorkspaceBounds = ManagementValidation.Rect(NormalWorkspaceBounds);
    }
    public uint Flags { get; } public uint ShowCommand { get; }
    public int MinX { get; } public int MinY { get; } public int MaxX { get; } public int MaxY { get; }
    public PixelRect NormalWorkspaceBounds { get; }
}
public sealed record WindowSelection
{
    public WindowSelection(long HandleValue, int ProcessId, string ExecutablePath, string ClassName)
    {
        if (HandleValue == 0 || ProcessId <= 0) throw new ArgumentException("Invalid selection.");
        this.HandleValue = HandleValue; this.ProcessId = ProcessId;
        this.ExecutablePath = ManagementValidation.Text(ExecutablePath); this.ClassName = ManagementValidation.Text(ClassName);
    }
    public long HandleValue { get; } public int ProcessId { get; } public string ExecutablePath { get; } public string ClassName { get; }
}
public sealed record CapturedWindow
{
    public CapturedWindow(NativeWindowIdentity Identity, PixelRect ScreenBounds, NativePlacementState Placement, SavedWindowState State)
    { this.Identity = Identity ?? throw new ArgumentNullException(nameof(Identity)); this.ScreenBounds = ManagementValidation.Rect(ScreenBounds); this.Placement = Placement ?? throw new ArgumentNullException(nameof(Placement)); this.State = ManagementValidation.Defined(State); }
    public NativeWindowIdentity Identity { get; } public PixelRect ScreenBounds { get; } public NativePlacementState Placement { get; } public SavedWindowState State { get; }
}
public enum MotionOutcome { Applied, NotFound, IdentityMismatch, Ineligible, NonNormal, NoMonitors, NoParkingSlot, Unrepresentable, Ambiguous, NativeFailure, VerificationFailed, Cancelled, JournalFailure, Blocked, Conflict }
public sealed record MotionResult(Guid WindowId, MotionOutcome Outcome, string? Message = null, int? NativeError = null, PixelRect? ObservedBounds = null);
public sealed record CaptureResult(CapturedWindow? Window, MotionOutcome Outcome, string? Message = null, int? NativeError = null);
public sealed record NativeMove(Guid WindowId, NativeWindowIdentity Identity, PixelRect Target, PixelRect? ExpectedBounds = null);
public sealed record RecoveryEntry
{
    public RecoveryEntry(Guid WindowId, NativeWindowIdentity Identity, PixelRect OriginalScreenBounds, NativePlacementState OriginalPlacement, SavedWindowState OriginalState)
    {
        this.WindowId = ManagementValidation.Id(WindowId); this.Identity = Identity ?? throw new ArgumentNullException(nameof(Identity)); this.OriginalScreenBounds = ManagementValidation.Rect(OriginalScreenBounds); this.OriginalPlacement = OriginalPlacement ?? throw new ArgumentNullException(nameof(OriginalPlacement)); this.OriginalState = ManagementValidation.Defined(OriginalState);
        if (OriginalPlacement.ShowCommand != (OriginalState switch { SavedWindowState.Normal => 1u, SavedWindowState.Minimized => 2u, SavedWindowState.Maximized => 3u, _ => 0u })) throw new ArgumentException("Saved placement show command disagrees with saved state.");
    }
    public Guid WindowId { get; } public NativeWindowIdentity Identity { get; } public PixelRect OriginalScreenBounds { get; } public NativePlacementState OriginalPlacement { get; } public SavedWindowState OriginalState { get; }
}
public sealed record RecoveryDocument
{
    public RecoveryDocument(int SchemaVersion, Guid SessionId, Guid WorkspaceId, DateTimeOffset CreatedUtc, CameraState OriginalCamera, IReadOnlyList<RecoveryEntry> PendingEntries)
    {
        if (SchemaVersion != 1 || CreatedUtc == default) throw new ArgumentException("Invalid recovery header.");
        this.SchemaVersion = SchemaVersion; this.SessionId = ManagementValidation.Id(SessionId); this.WorkspaceId = ManagementValidation.Id(WorkspaceId); this.CreatedUtc = CreatedUtc;
        this.OriginalCamera = OriginalCamera ?? throw new ArgumentNullException(nameof(OriginalCamera));
        ArgumentNullException.ThrowIfNull(PendingEntries);
        var copy = PendingEntries.ToArray();
        if (copy.Length > 10000 || copy.Any(e => e is null) || copy.Select(e => e.WindowId).Distinct().Count() != copy.Length || copy.Select(e => e.Identity.LifetimeId).Distinct().Count() != copy.Length) throw new ArgumentException("Invalid recovery entries.");
        this.PendingEntries = Array.AsReadOnly(copy);
    }
    public int SchemaVersion { get; } public Guid SessionId { get; } public Guid WorkspaceId { get; } public DateTimeOffset CreatedUtc { get; } public CameraState OriginalCamera { get; } public IReadOnlyList<RecoveryEntry> PendingEntries { get; }
}
public enum JournalReadKind { Missing, Valid, Unreadable, UnsupportedVersion }
public sealed record JournalReadResult(JournalReadKind Kind, RecoveryDocument? Document, string? Message = null);
public interface IRecoveryJournal : IAsyncDisposable
{
    Task<JournalReadResult> ReadAsync(CancellationToken cancellationToken);
    Task WriteAsync(RecoveryDocument document, CancellationToken cancellationToken);
}
public interface IWindowMotionPlatform
{
    CaptureResult Capture(WindowSelection selection);
    CaptureResult Observe(NativeWindowIdentity identity);
    DesktopTopology ReadTopology();
    IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken);
    MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup);
    void ReleaseIdentity(NativeWindowIdentity identity);
}
/// <summary>Optional positive proof; uncertainty or loss of a marker alone must return false.</summary>
public interface IWindowLifetimeVerifier
{
    bool IsLifetimeClosed(NativeWindowIdentity identity);
}
public enum ManagementState { Initializing, Ready, Managing, RecoveryRequired, Recovering, JournalBlocked, Closed }
public sealed record SuspendedMonitorPin(Guid WindowId, string MonitorId);
public sealed record ManagementSnapshot
{
    public ManagementSnapshot(ManagementState State, IReadOnlyList<Guid> ManagedWindowIds, IReadOnlyList<MotionResult> Results, int PendingRecoveryCount, string? Message = null, IReadOnlyList<SuspendedMonitorPin>? SuspendedPins = null, IReadOnlyList<Persistence.SavedMonitorPin>? MonitorPins = null)
    { this.State = ManagementValidation.Defined(State); this.ManagedWindowIds = Array.AsReadOnly(ManagedWindowIds.ToArray()); this.Results = Array.AsReadOnly(Results.ToArray()); if (PendingRecoveryCount < 0) throw new ArgumentOutOfRangeException(nameof(PendingRecoveryCount)); this.PendingRecoveryCount = PendingRecoveryCount; this.Message = Message; this.SuspendedPins = Array.AsReadOnly((SuspendedPins ?? []).ToArray()); this.MonitorPins = Array.AsReadOnly((MonitorPins ?? []).ToArray()); }
    public ManagementState State { get; } public IReadOnlyList<Guid> ManagedWindowIds { get; } public IReadOnlyList<MotionResult> Results { get; } public int PendingRecoveryCount { get; } public string? Message { get; }
    public IReadOnlyList<SuspendedMonitorPin> SuspendedPins { get; }
    public IReadOnlyList<Persistence.SavedMonitorPin> MonitorPins { get; }
}
