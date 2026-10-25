namespace InfiniteDesktopComposer.Infrastructure.Windows.Input;

internal static class NativeInputTimestamp
{
    /// <summary>Maps Win32's wrapping millisecond event time to the nearest 64-bit uptime epoch.</summary>
    public static double Expand(uint nativeTimestamp, long currentUptimeMilliseconds)
    {
        var offsetFromCurrent = unchecked((int)(nativeTimestamp - (uint)currentUptimeMilliseconds));
        return currentUptimeMilliseconds + (double)offsetFromCurrent;
    }
}
