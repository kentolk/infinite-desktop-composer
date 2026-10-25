using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Overview;

public readonly record struct ThumbnailSize(int Width, int Height);
public enum ThumbnailStatus { Available, Unavailable, IdentityMismatch, Closed }
public sealed record ThumbnailResult(ThumbnailStatus Status, int? HResult = null, string? Message = null)
{
    public bool IsAvailable => Status == ThumbnailStatus.Available;
}
public sealed record ThumbnailCreation(WindowsDwmThumbnail? Thumbnail, ThumbnailStatus Status, int? HResult = null, string? Message = null);

public sealed class WindowsDwmThumbnail : IDisposable
{
    private const int InvalidArgument = unchecked((int)0x80070057);
    private readonly object gate = new();
    private readonly nint destination;
    private readonly NativeWindowIdentity source;
    private readonly IWindowMotionPlatform validator;
    private nint registration;
    private bool closed;
    private ThumbnailSize sourceSize;
    private static int activeRegistrations;

    private WindowsDwmThumbnail(nint destination, NativeWindowIdentity source, IWindowMotionPlatform validator, nint registration)
    {
        this.destination = destination;
        this.source = source;
        this.validator = validator;
        this.registration = registration;
        Interlocked.Increment(ref activeRegistrations);
    }

    /// <summary>Outstanding owned registrations; failed cleanup remains counted until a later successful retry.</summary>
    public static int ActiveRegistrationCount => Volatile.Read(ref activeRegistrations);
    public ThumbnailSize SourceSize { get { lock (gate) return sourceSize; } }
    public int? LastCleanupHResult { get; private set; }

    public static ThumbnailCreation TryCreate(long destinationHandle, NativeWindowIdentity source, IWindowMotionPlatform validator)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(validator);
        WindowsDwmThumbnail? thumbnail = null;
        try
        {
            var destination = checked((nint)destinationHandle);
            if (!ValidDestination(destination)) return new(null, ThumbnailStatus.Unavailable, InvalidArgument, "Preview destination must be an owned top-level window.");
            var observed = validator.Observe(source);
            if (observed.Window is null) return new(null, SourceStatus(observed), Message: observed.Message);
            var sourceHandle = checked((nint)source.HandleValue);
            if (sourceHandle == destination || DwmNativeMethods.GetAncestor(sourceHandle, 2) != sourceHandle)
                return new(null, ThumbnailStatus.Unavailable, InvalidArgument, "Preview source must be a different top-level window.");
            var result = DwmNativeMethods.DwmRegisterThumbnail(destination, sourceHandle, out var registration);
            if (result < 0 || registration == 0) return new(null, ThumbnailStatus.Unavailable, result, "DWM thumbnail registration unavailable.");
            thumbnail = new(destination, source, validator, registration);
            result = DwmNativeMethods.DwmQueryThumbnailSourceSize(registration, out var size);
            if (result < 0 || size.Width <= 0 || size.Height <= 0)
            {
                thumbnail.Dispose();
                return new(null, ThumbnailStatus.Unavailable, result, "DWM source size unavailable.");
            }
            thumbnail.sourceSize = new(size.Width, size.Height);
            observed = validator.Observe(source);
            if (observed.Window is null || !ValidDestination(destination))
            {
                thumbnail.Dispose();
                return new(null, observed.Window is null ? SourceStatus(observed) : ThumbnailStatus.Unavailable, Message: "Window changed while creating preview.");
            }
            return new(thumbnail, ThumbnailStatus.Available);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            thumbnail?.Dispose();
            return new(null, ThumbnailStatus.Unavailable, error.HResult, error.Message);
        }
    }

    public ThumbnailResult Update(PixelRect destination, PixelRect? sourceCrop = null, bool visible = true)
    {
        lock (gate)
        {
            if (closed) return new(ThumbnailStatus.Closed);
            try
            {
                var observed = validator.Observe(source);
                if (observed.Window is null) return Fail(SourceStatus(observed), null, observed.Message ?? "Preview source no longer available.");
                if (!ValidDestination(this.destination) || !DwmNativeMethods.GetClientRect(this.destination, out var client)
                    || !destination.IsUsable || destination.Left < 0 || destination.Top < 0 || destination.Right > client.Right || destination.Bottom > client.Bottom)
                    return Fail(ThumbnailStatus.Unavailable, InvalidArgument, "Preview rectangle is outside its owned client area.");
                var result = DwmNativeMethods.DwmQueryThumbnailSourceSize(registration, out var size);
                if (result < 0 || size.Width <= 0 || size.Height <= 0)
                    return Fail(ThumbnailStatus.Unavailable, result, "DWM source size unavailable.");
                sourceSize = new(size.Width, size.Height);
                if (sourceCrop is { } crop && (!crop.IsUsable || crop.Left < 0 || crop.Top < 0 || crop.Right > size.Width || crop.Bottom > size.Height))
                    return Fail(ThumbnailStatus.Unavailable, InvalidArgument, "Invalid preview source crop.");
                var properties = CreateProperties(destination, sourceCrop, sourceSize, visible);
                result = DwmNativeMethods.DwmUpdateThumbnailProperties(registration, in properties);
                return result >= 0 ? new(ThumbnailStatus.Available) : Fail(ThumbnailStatus.Unavailable, result, "DWM preview update failed.");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return Fail(ThumbnailStatus.Unavailable, error.HResult, error.Message);
            }
        }
    }

    internal static DwmNativeMethods.ThumbnailProperties CreateProperties(PixelRect destination, PixelRect? sourceCrop, ThumbnailSize size, bool visible) => new()
    {
        // RECTSOURCE is persistent DWM state: explicitly restore the whole source after clipping.
        Flags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10,
        Destination = DwmNativeMethods.Rect.From(destination),
        Source = DwmNativeMethods.Rect.From(sourceCrop ?? new(0, 0, size.Width, size.Height)),
        Opacity = 255, Visible = visible ? 1 : 0, SourceClientAreaOnly = 0
    };

    private ThumbnailResult Fail(ThumbnailStatus status, int? result, string message)
    {
        closed = true;
        ReleaseRegistration();
        return new(status, result, message);
    }

    private static ThumbnailStatus SourceStatus(CaptureResult observation) => observation.Outcome == MotionOutcome.IdentityMismatch
        ? ThumbnailStatus.IdentityMismatch : ThumbnailStatus.Unavailable;

    private static bool ValidDestination(nint destination) => destination != 0 && NativeMethods.IsWindow(destination)
        && DwmNativeMethods.GetAncestor(destination, 2) == destination
        && NativeMethods.GetWindowThreadProcessId(destination, out var process) != 0 && process == Environment.ProcessId;

    private void ReleaseRegistration()
    {
        if (registration == 0) return;
        try
        {
            var result = DwmNativeMethods.DwmUnregisterThumbnail(registration);
            LastCleanupHResult = result;
            // A source/destination closure can already invalidate the native relationship.
            if (result >= 0 || result == InvalidArgument)
            {
                registration = 0;
                Interlocked.Decrement(ref activeRegistrations);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { LastCleanupHResult = error.HResult; }
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            ReleaseRegistration();
            if (registration == 0) GC.SuppressFinalize(this);
        }
    }

    ~WindowsDwmThumbnail() { ReleaseRegistration(); }
}
