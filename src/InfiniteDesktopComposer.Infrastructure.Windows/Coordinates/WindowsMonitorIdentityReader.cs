using System.Collections.ObjectModel;
using System.Runtime.InteropServices;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Coordinates;

/// <summary>Maps a current GDI source name to an unambiguous monitor device interface path.</summary>
internal static class WindowsMonitorIdentityReader
{
    private const uint ActivePaths = 2;
    internal static IReadOnlyDictionary<string, string> Read()
    {
        // Display configuration may change between buffer sizing and querying. Never loop forever.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (DisplayConfigNativeMethods.GetDisplayConfigBufferSizes(ActivePaths, out var pathCount, out var modeCount) != 0 ||
                pathCount == 0 || pathCount > 4096 || modeCount > 16384) return SelectUnambiguous([]);
            var paths = new DisplayConfigNativeMethods.PathInfo[pathCount];
            var modes = new DisplayConfigNativeMethods.ModeInfo[modeCount];
            var status = DisplayConfigNativeMethods.QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (status == 122) continue;
            if (status != 0 || pathCount > paths.Length) return SelectUnambiguous([]);
            var mappings = new List<(string Source, string Path)>();
            foreach (var path in paths.Take(checked((int)pathCount)))
            {
                if ((path.Flags & 1) == 0 || path.Target.Available == 0) continue;
                var source = new DisplayConfigNativeMethods.SourceName { Header = new() {
                    Type = 1, Size = (uint)Marshal.SizeOf<DisplayConfigNativeMethods.SourceName>(), Adapter = path.Source.Adapter, Id = path.Source.Id }, Name = "" };
                var target = new DisplayConfigNativeMethods.TargetName { Header = new() {
                    Type = 2, Size = (uint)Marshal.SizeOf<DisplayConfigNativeMethods.TargetName>(), Adapter = path.Target.Adapter, Id = path.Target.Id }, FriendlyName = "", DevicePath = "" };
                if (DisplayConfigNativeMethods.GetSourceName(ref source) != 0 || DisplayConfigNativeMethods.GetTargetName(ref target) != 0)
                    return SelectUnambiguous([]);
                mappings.Add((source.Name, target.DevicePath));
            }
            return SelectUnambiguous(mappings);
        }
        return SelectUnambiguous([]);
    }

    internal static IReadOnlyDictionary<string, string> SelectUnambiguous(IEnumerable<(string Source, string Path)> mappings)
    {
        var copy = mappings.ToArray();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathOwners = copy.Where(m => !string.IsNullOrWhiteSpace(m.Source) && !string.IsNullOrWhiteSpace(m.Path))
            .GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(m => m.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var source in copy.Where(m => !string.IsNullOrWhiteSpace(m.Source)).GroupBy(m => m.Source, StringComparer.OrdinalIgnoreCase))
        {
            if (source.Any(m => string.IsNullOrWhiteSpace(m.Path))) continue;
            var paths = source.Select(m => m.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 1 && pathOwners[paths[0]] == 1 && paths[0].StartsWith(@"\\?\", StringComparison.Ordinal))
                result[source.Key] = paths[0].ToUpperInvariant();
        }
        return new ReadOnlyDictionary<string, string>(result);
    }
}
