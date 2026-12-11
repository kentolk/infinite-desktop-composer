using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Management;

/// <summary>Moves only explicitly captured, freshly eligible windows carrying their live lifetime nonce.</summary>
public sealed partial class WindowsWindowMotionPlatform(DiagnosticOptions options) : IWindowMotionPlatform, IWindowLifetimeVerifier
{
    private readonly DiagnosticOptions options = options ?? throw new ArgumentNullException(nameof(options));
    private DesktopPreferences userExclusions = DesktopPreferences.Default;
    private readonly WindowsWindowCatalog catalog = new();
    private static string Property(NativeWindowIdentity identity) => "InfiniteDesktopComposer.Identity." + identity.LifetimeId.ToString("N");
    private static nint Handle(NativeWindowIdentity identity) => checked((nint)identity.HandleValue);

    /// <summary>Additional enrollment policy only; existing movement and Recovery keep their original eligibility checks.</summary>
    public void UpdateUserExclusions(IEnumerable<string>? processNames, IEnumerable<string>? classNames)
        => Volatile.Write(ref userExclusions, new(excludedProcessNames: processNames, excludedClassNames: classNames));

    public CaptureResult Capture(WindowSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        try
        {
            using var dpi = new MovementNativeMethods.PhysicalDpiScope();
            if (!dpi.Active) return new(null, MotionOutcome.NativeFailure, "Physical DPI context unavailable.");
            var handle = checked((nint)selection.HandleValue);
            var observation = catalog.Inspect(handle, options);
            if (observation is null) return new(null, MotionOutcome.NotFound);
            var facts = observation.Facts;
            if (facts.ProcessId != selection.ProcessId || !StringComparer.OrdinalIgnoreCase.Equals(facts.ExecutablePath, selection.ExecutablePath) ||
                !StringComparer.Ordinal.Equals(facts.ClassName, selection.ClassName)) return new(null, MotionOutcome.IdentityMismatch);
            if (!observation.Decision.IsCandidate) return new(null, MotionOutcome.Ineligible, string.Join(", ", observation.Decision.Reasons));
            var exclusions = Volatile.Read(ref userExclusions);
            if (exclusions.ExcludedProcessNames.Contains(facts.ProcessName, StringComparer.OrdinalIgnoreCase) ||
                exclusions.ExcludedClassNames.Contains(facts.ClassName, StringComparer.OrdinalIgnoreCase))
                return new(null, MotionOutcome.Ineligible, "Excluded from new enrollment by user preferences.");
            var thread = NativeMethods.GetWindowThreadProcessId(handle, out var pid);
            if (!TryGetProcessStartFileTimeUtc(selection.ProcessId, out var creationTime))
                return new(null, MotionOutcome.IdentityMismatch);
            var identity = new NativeWindowIdentity(Guid.NewGuid(), selection.HandleValue, selection.ProcessId,
                creationTime, thread, selection.ExecutablePath, selection.ClassName);
            if (pid != selection.ProcessId || thread == 0 || !NativeMethods.IsWindow(handle)) return new(null, MotionOutcome.IdentityMismatch);
            if (!MovementNativeMethods.SetPropW(handle, Property(identity), 1)) return new(null, MotionOutcome.NativeFailure, "Could not attach lifetime nonce.", Marshal.GetLastPInvokeError());
            var result = Observe(identity);
            if (result.Window is null) ReleaseIdentity(identity);
            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return new(null, MotionOutcome.NativeFailure, error.Message); }
    }

    public CaptureResult Observe(NativeWindowIdentity identity)
    {
        try
        {
            using var dpi = new MovementNativeMethods.PhysicalDpiScope();
            if (!dpi.Active) return new(null, MotionOutcome.NativeFailure, "Physical DPI context unavailable.");
            var result = Validate(identity, out var facts);
            if (result != MotionOutcome.Applied) return new(null, result);
            var handle = Handle(identity);
            var placement = MovementNativeMethods.Placement.Empty();
            if (!MovementNativeMethods.GetWindowPlacement(handle, ref placement) || !NativeMethods.GetWindowRect(handle, out var bounds))
                return new(null, MotionOutcome.NativeFailure, "Could not read live window placement.", Marshal.GetLastPInvokeError());
            if (!FastIdentity(identity)) return new(null, MotionOutcome.IdentityMismatch);
            var state = facts!.IsMinimized ? SavedWindowState.Minimized : facts.IsMaximized ? SavedWindowState.Maximized : SavedWindowState.Normal;
            var showCommand = placement.ShowCommand is 1 or 2 or 3
                ? placement.ShowCommand
                : placement.ShowCommand != 0
                    ? state switch { SavedWindowState.Minimized => 2u, SavedWindowState.Maximized => 3u, _ => 1u }
                    : placement.ShowCommand;
            return new(new(identity, MovementNativeMethods.ToPixel(bounds), new(placement.Flags, showCommand,
                placement.Minimum.X, placement.Minimum.Y, placement.Maximum.X, placement.Maximum.Y, MovementNativeMethods.ToPixel(placement.Normal)), state), MotionOutcome.Applied);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return new(null, MotionOutcome.NativeFailure, error.Message); }
    }

    public DesktopTopology ReadTopology()
    {
        using var dpi = new MovementNativeMethods.PhysicalDpiScope();
        if (!dpi.Active) return new([]);
        var monitors = new List<ProjectionMonitor>();
        var persistentIds = Coordinates.WindowsMonitorIdentityReader.Read();
        var incomplete = false;
        NativeMethods.MonitorCallback callback = (nint monitor, nint _, ref NativeMethods.Rect rectangle, nint data) =>
        {
            try
            {
                var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(), Device = "" };
                if (!NativeMethods.GetMonitorInfoW(monitor, ref info)) { incomplete = true; return true; }
                var bounds = MovementNativeMethods.ToPixel(info.Monitor);
                var work = MovementNativeMethods.ToPixel(info.Work);
                if (bounds.IsUsable && work.IsUsable) monitors.Add(new(monitor.ToInt64().ToString(), Screen(bounds), Screen(work), (info.Flags & 1) != 0,
                    persistentId: persistentIds.GetValueOrDefault(info.Device)));
                else incomplete = true;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { incomplete = true; }
            return true;
        };
        var success = NativeMethods.EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);
        return new(success && !incomplete ? monitors : []);
    }

    public IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken)
        => MoveBatch(moves, cancellationToken, null);

    internal IReadOnlyList<MotionResult> MoveBatch(IReadOnlyList<NativeMove> moves, CancellationToken cancellationToken, Action? beforeAdmission)
    {
        ArgumentNullException.ThrowIfNull(moves);
        using var dpi = new MovementNativeMethods.PhysicalDpiScope();
        if (!dpi.Active) return moves.Select(m => new MotionResult(m.WindowId, MotionOutcome.NativeFailure, "Physical DPI context unavailable.")).ToArray();
        var results = new Dictionary<Guid, MotionResult>();
        var eligible = new List<NativeMove>();
        foreach (var move in moves)
        {
            var outcome = cancellationToken.IsCancellationRequested ? MotionOutcome.Cancelled : !InEnvelope(move.Target) ? MotionOutcome.Unrepresentable : Validate(move.Identity, out var facts);
            if (outcome == MotionOutcome.Applied)
            {
                var observed = Observe(move.Identity);
                if (observed.Window is null) outcome = observed.Outcome;
                else if (observed.Window.State != SavedWindowState.Normal) outcome = MotionOutcome.NonNormal;
            }
            if (outcome == MotionOutcome.Applied) eligible.Add(move);
            else results[move.WindowId] = new(move.WindowId, outcome);
        }
        if (eligible.Count == 0) return moves.Select(m => results[m.WindowId]).ToArray();
        if (cancellationToken.IsCancellationRequested)
        {
            foreach (var move in eligible) results[move.WindowId] = new(move.WindowId, MotionOutcome.Cancelled);
            return moves.Select(m => results[m.WindowId]).ToArray();
        }
        beforeAdmission?.Invoke(); // Internal deterministic race seam; production supplies no callback.
        var batch = MovementNativeMethods.BeginDeferWindowPos(eligible.Count);
        var batchFailed = batch == 0;
        var admitted = new List<NativeMove>();
        foreach (var move in eligible)
        {
            // Preparation is not authorization: metadata, eligibility and show state can change
            // while other entries are prepared. Recheck each entry at its actual native admission.
            var outcome = cancellationToken.IsCancellationRequested ? MotionOutcome.Cancelled : Validate(move.Identity, out _);
            if (outcome == MotionOutcome.Applied && (NativeMethods.IsIconic(Handle(move.Identity)) || NativeMethods.IsZoomed(Handle(move.Identity))))
                outcome = MotionOutcome.NonNormal;
            if (outcome == MotionOutcome.Applied && move.ExpectedBounds is { } expected)
            {
                var observed = Observe(move.Identity);
                if (observed.Window is null) outcome = observed.Outcome;
                else if (observed.Window.State != SavedWindowState.Normal) outcome = MotionOutcome.NonNormal;
                else if (observed.Window.ScreenBounds != expected)
                {
                    results[move.WindowId] = new(move.WindowId, MotionOutcome.Conflict,
                        "Window geometry changed before native admission.", ObservedBounds: observed.Window.ScreenBounds);
                    continue;
                }
            }
            if (outcome != MotionOutcome.Applied) { results[move.WindowId] = new(move.WindowId, outcome); continue; }
            admitted.Add(move);
            if (batchFailed) continue;
            var flags = MovementNativeMethods.MoveFlags;
            if (NativeMethods.GetWindowRect(Handle(move.Identity), out var currentRect) &&
                (currentRect.Right - currentRect.Left) == move.Target.Width &&
                (currentRect.Bottom - currentRect.Top) == move.Target.Height)
                flags |= 0x0001; // SWP_NOSIZE
            batch = MovementNativeMethods.DeferWindowPos(batch, Handle(move.Identity), 0, move.Target.Left, move.Target.Top,
                checked((int)move.Target.Width), checked((int)move.Target.Height), flags);
            batchFailed = batch == 0;
        }
        // A validation/cancellation skip retains a valid HDWP, including an empty batch.
        // Only an API-failed Defer invalidates the handle and forbids End.
        if (!batchFailed) batchFailed = !MovementNativeMethods.EndDeferWindowPos(batch);
        foreach (var move in admitted)
            results[move.WindowId] = batchFailed ? MoveSingle(move, cancellationToken) : Verify(move.WindowId, move.Identity, move.Target);
        return moves.Select(m => results[m.WindowId]).ToArray();
    }

    private MotionResult MoveSingle(NativeMove move, CancellationToken token)
    {
        if (token.IsCancellationRequested) return new(move.WindowId, MotionOutcome.Cancelled);
        var valid = Validate(move.Identity, out var facts);
        if (valid != MotionOutcome.Applied) return new(move.WindowId, valid);
        if (facts!.IsMinimized || facts.IsMaximized) return new(move.WindowId, MotionOutcome.NonNormal);
        if (move.ExpectedBounds is { } expected)
        {
            var observed = Observe(move.Identity);
            if (observed.Window is null) return new(move.WindowId, observed.Outcome, observed.Message, observed.NativeError);
            if (observed.Window.State != SavedWindowState.Normal) return new(move.WindowId, MotionOutcome.NonNormal);
            // EndDeferWindowPos can fail after applying this entry. Acknowledge its exact
            // target instead of mistaking our completed move for an external conflict.
            if (observed.Window.ScreenBounds == move.Target) return Verify(move.WindowId, move.Identity, move.Target);
            if (observed.Window.ScreenBounds != expected) return new(move.WindowId, MotionOutcome.Conflict,
                "Window geometry changed before single native admission.", ObservedBounds: observed.Window.ScreenBounds);
        }
        var flags = MovementNativeMethods.MoveFlags;
        if (NativeMethods.GetWindowRect(Handle(move.Identity), out var currentRect) &&
            (currentRect.Right - currentRect.Left) == move.Target.Width &&
            (currentRect.Bottom - currentRect.Top) == move.Target.Height)
            flags |= 0x0001; // SWP_NOSIZE
        if (!MovementNativeMethods.SetWindowPos(Handle(move.Identity), 0, move.Target.Left, move.Target.Top,
            checked((int)move.Target.Width), checked((int)move.Target.Height), flags))
            return new(move.WindowId, MotionOutcome.NativeFailure, NativeError: Marshal.GetLastPInvokeError());
        return Verify(move.WindowId, move.Identity, move.Target);
    }

    public MotionResult Restore(RecoveryEntry entry, DesktopTopology topology, bool startup)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(topology);
        if (topology.Monitors.Count == 0) return new(entry.WindowId, MotionOutcome.NoMonitors);
        using var dpi = new MovementNativeMethods.PhysicalDpiScope();
        if (!dpi.Active) return new(entry.WindowId, MotionOutcome.NativeFailure, "Physical DPI context unavailable.");
        try
        {
            // Process lifetime must match before inspecting or enumerating possible HWNDs.
            if (!ProcessMatches(entry.Identity)) return new(entry.WindowId, MotionOutcome.IdentityMismatch);
            var identity = entry.Identity;
            if (!FastIdentity(identity))
            {
                var candidates = FindLifetime(identity);
                if (candidates.Count > 1) return new(entry.WindowId, MotionOutcome.Ambiguous, "Multiple live windows carry the original lifetime nonce.");
                if (candidates.Count == 0) return new(entry.WindowId, NativeMethods.IsWindow(Handle(identity)) ? MotionOutcome.IdentityMismatch : MotionOutcome.NotFound);
                identity = candidates[0];
            }
            var valid = Validate(identity, out _);
            if (valid != MotionOutcome.Applied) return new(entry.WindowId, valid);
            if (entry.OriginalState == SavedWindowState.Normal)
            {
                var target = Fit(entry.OriginalScreenBounds, topology);
                if (!InEnvelope(target)) return new(entry.WindowId, MotionOutcome.Unrepresentable);
                if (NativeMethods.IsIconic(Handle(identity)) || NativeMethods.IsZoomed(Handle(identity)))
                {
                    // State-changing emergency restoration can activate according to Windows show-state semantics.
                    var raw = ToNative(entry.OriginalPlacement);
                    if (!MovementNativeMethods.SetWindowPlacement(Handle(identity), in raw)) return new(entry.WindowId, MotionOutcome.NativeFailure, NativeError: Marshal.GetLastPInvokeError());
                }
                return MoveSingle(new(entry.WindowId, identity, target), CancellationToken.None);
            }
            var placement = ToNative(entry.OriginalPlacement);
            if (!MovementNativeMethods.SetWindowPlacement(Handle(identity), in placement))
                return new(entry.WindowId, MotionOutcome.NativeFailure, NativeError: Marshal.GetLastPInvokeError());
            var observed = Observe(identity);
            return observed.Window is { } window && window.State == entry.OriginalState && ReachableState(window, topology)
                ? new(entry.WindowId, MotionOutcome.Applied, ObservedBounds: window.ScreenBounds)
                : new(entry.WindowId, MotionOutcome.VerificationFailed, "Native show state or reachable restored placement could not be verified.");
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return new(entry.WindowId, MotionOutcome.NativeFailure, error.Message); }
    }

    public void ReleaseIdentity(NativeWindowIdentity identity)
    {
        // Remove only our exact property from the exact surviving lifetime; never remove another application's metadata.
        if (FastIdentity(identity)) MovementNativeMethods.RemovePropW(Handle(identity), Property(identity));
        else if (ProcessMatches(identity))
        {
            var candidates = FindLifetime(identity);
            if (candidates.Count == 1) MovementNativeMethods.RemovePropW(Handle(candidates[0]), Property(identity));
        }
    }

    /// <summary>Proves an ended lifetime conservatively; loss of a marker on a surviving HWND is not proof.</summary>
    public bool IsLifetimeClosed(NativeWindowIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        try
        {
            Process process;
            try { process = Process.GetProcessById(identity.ProcessId); }
            catch (ArgumentException) { return true; } // Valid positive PID is no longer present.
            using (process)
            {
                if (process.HasExited || process.StartTime.ToUniversalTime().ToFileTimeUtc() != identity.ProcessCreationFileTimeUtc)
                    return true;
            }

            var original = Handle(identity);
            var thread = NativeMethods.GetWindowThreadProcessId(original, out var pid);
            if (thread == identity.ThreadId && pid == identity.ProcessId) return false;
            if (NativeMethods.IsWindow(original) && (thread == 0 || pid == 0)) return false;

            var found = false;
            var uncertain = false;
            var property = Property(identity);
            NativeMethods.WindowCallback callback = (window, _) =>
            {
                var value = MovementNativeMethods.GetPropW(window, property);
                var error = Marshal.GetLastPInvokeError();
                if (value == 1) found = true;
                // GetProp reports ERROR_FILE_NOT_FOUND for an absent property on current Windows.
                // Access failures or any other error on a surviving HWND remain uncertain.
                else if (value == 0 && error is not (0 or 2) && NativeMethods.IsWindow(window)) uncertain = true;
                return true;
            };
            var complete = NativeMethods.EnumWindows(callback, 0);
            GC.KeepAlive(callback);
            if (!complete || found || uncertain) return false;
            // Revalidate after enumeration as the original handle may have changed during the scan.
            thread = NativeMethods.GetWindowThreadProcessId(original, out pid);
            return !(thread == identity.ThreadId && pid == identity.ProcessId) &&
                (!NativeMethods.IsWindow(original) || thread != 0 && pid != 0);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or OverflowException)
        { return false; }
    }

    private MotionOutcome Validate(NativeWindowIdentity identity, out WindowFacts? facts)
    {
        facts = null;
        if (!ProcessMatches(identity)) return MotionOutcome.IdentityMismatch;
        if (!NativeMethods.IsWindow(Handle(identity))) return MotionOutcome.NotFound;
        if (!FastIdentity(identity)) return MotionOutcome.IdentityMismatch;
        var current = catalog.Inspect(Handle(identity), options);
        if (current is null) return MotionOutcome.NotFound;
        facts = current.Facts;
        if (facts.ProcessId != identity.ProcessId || !StringComparer.OrdinalIgnoreCase.Equals(facts.ExecutablePath, identity.ExecutablePath) ||
            !StringComparer.Ordinal.Equals(facts.ClassName, identity.ClassName) || !FastIdentity(identity)) return MotionOutcome.IdentityMismatch;
        return current.Decision.IsCandidate ? MotionOutcome.Applied : MotionOutcome.Ineligible;
    }
    private static bool TryGetProcessStartFileTimeUtc(int processId, out long creationTime)
    {
        creationTime = 0;
        if (processId <= 0) return false;
        using var native = NativeMethods.OpenProcess(0x1000, false, (uint)processId);
        return !native.IsInvalid && NativeMethods.GetProcessTimes(native, out creationTime, out _, out _, out _) && creationTime > 0;
    }
    private static bool ProcessMatches(NativeWindowIdentity identity)
    {
        try
        {
            using var native = NativeMethods.OpenProcess(0x1000, false, (uint)identity.ProcessId);
            if (native.IsInvalid || !NativeMethods.GetProcessTimes(native, out var creationTime, out _, out _, out _) ||
                creationTime != identity.ProcessCreationFileTimeUtc) return false;
            var path = new StringBuilder(32768); var length = (uint)path.Capacity;
            return NativeMethods.QueryFullProcessImageNameW(native, 0, path, ref length) &&
                StringComparer.OrdinalIgnoreCase.Equals(path.ToString(), identity.ExecutablePath);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }
    private List<NativeWindowIdentity> FindLifetime(NativeWindowIdentity identity)
    {
        var candidates = new List<NativeWindowIdentity>();
        // Caller already validated original process lifetime and executable. Never use fuzzy matching.
        NativeMethods.WindowCallback callback = (window, _) =>
        {
            if (NativeMethods.GetWindowThreadProcessId(window, out var pid) != identity.ThreadId || pid != identity.ProcessId ||
                MovementNativeMethods.GetPropW(window, Property(identity)) != 1) return true;
            var candidate = new NativeWindowIdentity(identity.LifetimeId, window.ToInt64(), identity.ProcessId, identity.ProcessCreationFileTimeUtc,
                identity.ThreadId, identity.ExecutablePath, identity.ClassName);
            if (Validate(candidate, out var candidateFacts) == MotionOutcome.Applied) candidates.Add(candidate);
            return true;
        };
        if (!NativeMethods.EnumWindows(callback, 0)) candidates.Clear();
        GC.KeepAlive(callback);
        return candidates;
    }
    private static bool FastIdentity(NativeWindowIdentity identity)
    {
        var handle = Handle(identity);
        return NativeMethods.IsWindow(handle) && NativeMethods.GetWindowThreadProcessId(handle, out var pid) == identity.ThreadId && pid == identity.ProcessId &&
            MovementNativeMethods.GetPropW(handle, Property(identity)) == 1;
    }
    private MotionResult Verify(Guid id, NativeWindowIdentity identity, PixelRect expected)
    {
        if (!FastIdentity(identity)) return new(id, MotionOutcome.IdentityMismatch);
        if (!NativeMethods.GetWindowRect(Handle(identity), out var rect)) return new(id, MotionOutcome.NativeFailure, NativeError: Marshal.GetLastPInvokeError());
        var actual = MovementNativeMethods.ToPixel(rect);
        return new(id, actual == expected ? MotionOutcome.Applied : MotionOutcome.VerificationFailed, actual == expected ? null : "Window or OS adjusted geometry.", ObservedBounds: actual);
    }
    private static bool InEnvelope(PixelRect rect) => rect.IsUsable && rect.Left >= -30000 && rect.Top >= -30000 && rect.Right <= 30000 && rect.Bottom <= 30000;
    private static bool ReachableState(CapturedWindow window, DesktopTopology topology)
    {
        if (window.State == SavedWindowState.Maximized)
            return topology.Monitors.Any(m => Screen(window.ScreenBounds).Intersects(m.WorkArea));
        // Minimized screen rects are icon coordinates. Check the saved normal titlebar in each
        // monitor's workspace plane, never pass these workspace coordinates to SetWindowPos.
        var normal = window.Placement.NormalWorkspaceBounds;
        return topology.Monitors.Any(m =>
        {
            var dx = m.WorkArea.Left - m.Bounds.Left;
            var dy = m.WorkArea.Top - m.Bounds.Top;
            var left = normal.Left + dx;
            var top = normal.Top + dy;
            return left >= m.WorkArea.Left && left + 32 <= m.WorkArea.Right && top >= m.WorkArea.Top && top + 24 <= m.WorkArea.Bottom;
        });
    }
    private static ScreenRect Screen(PixelRect rect) => new(new(rect.Left, rect.Top), new(rect.Width, rect.Height));
    private static MovementNativeMethods.Placement ToNative(NativePlacementState state) => new() {
        Length = (uint)Marshal.SizeOf<MovementNativeMethods.Placement>(), Flags = state.Flags & ~4u, ShowCommand = state.ShowCommand,
        Minimum = new() { X = state.MinX, Y = state.MinY }, Maximum = new() { X = state.MaxX, Y = state.MaxY }, Normal = MovementNativeMethods.ToNative(state.NormalWorkspaceBounds) };
    private static PixelRect Fit(PixelRect original, DesktopTopology topology)
    {
        static double Area(PixelRect rect, ScreenRect area) => Math.Max(0, Math.Min(rect.Right, area.Right) - Math.Max(rect.Left, area.Left)) * Math.Max(0, Math.Min(rect.Bottom, area.Bottom) - Math.Max(rect.Top, area.Top));
        static double Distance(PixelRect rect, ScreenRect area) => Math.Pow(Math.Max(Math.Max(area.Left - rect.Right, rect.Left - area.Right), 0), 2) + Math.Pow(Math.Max(Math.Max(area.Top - rect.Bottom, rect.Top - area.Bottom), 0), 2);
        var monitor = topology.Monitors.OrderByDescending(m => Area(original, m.WorkArea)).ThenBy(m => Distance(original, m.WorkArea)).ThenByDescending(m => m.IsPrimary).First();
        var work = monitor.WorkArea;
        var left = (int)Math.Clamp(original.Left, work.Left, Math.Max(work.Left, work.Right - original.Width));
        var top = (int)Math.Clamp(original.Top, work.Top, Math.Max(work.Top, work.Bottom - original.Height));
        return new(left, top, checked(left + (int)original.Width), checked(top + (int)original.Height));
    }
}
