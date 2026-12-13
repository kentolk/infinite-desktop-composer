using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Application.Management;

/// <summary>
/// Performs the native work behind Enter activation of a phantom: restoring a minimized origin
/// or relaunching a closed one. Implementations own process security and elevation handling;
/// the engine only decides which operation a phantom kind requires.
/// </summary>
public interface IPhantomActivationService
{
    /// <summary>Restores a minimized origin window (ShowWindow) and returns true on confirmed restoration.</summary>
    Task<bool> RestoreAsync(PhantomWindow phantom, CancellationToken cancellationToken);

    /// <summary>Relaunches a closed origin process at its canvas position and returns true on a confirmed window.</summary>
    Task<bool> RelaunchAsync(PhantomWindow phantom, CancellationToken cancellationToken);
}

/// <summary>Best-effort window title reader. Absent or failing reads simply leave a phantom titleless.</summary>
public interface IWindowTitleSource
{
    string? ReadTitle(long handleValue);
}