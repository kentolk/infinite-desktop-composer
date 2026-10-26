using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

/// <summary>Explicit saved-layout restoration only; ordinary movement never normalizes show state.</summary>
public interface ISavedWindowStatePlatform
{
    MotionResult ApplySavedState(Guid windowId, NativeWindowIdentity identity, PixelRect target,
        SavedWindowState state, CancellationToken cancellationToken);
}

/// <summary>Validated physical normal geometry for initially minimized/maximized enrollment.</summary>
public interface ISavedWindowNormalGeometry
{
    PixelRect? ReadNormalBounds(NativeWindowIdentity identity);
}
