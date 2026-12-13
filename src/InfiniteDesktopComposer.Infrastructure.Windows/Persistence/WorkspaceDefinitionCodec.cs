using System.Text;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

internal static class WorkspaceDefinitionCodec
{
    private const int MaximumBytes = 16 * 1024 * 1024;
    public static string Encode(WorkspaceDefinition definition)
    {
        if (definition.Session.Windows.Count > 10000) throw new InvalidDataException("Too many saved windows.");
        var result = JsonSerializer.Serialize(definition); ValidateSize(result); return result;
    }
    public static WorkspaceDefinition Decode(string json)
    {
        try
        {
            ValidateSize(json); using var parsed = JsonDocument.Parse(json); var root = parsed.RootElement;
            var session = root.GetProperty("Session"); var identity = session.GetProperty("Workspace");
            var workspace = new WorkspaceIdentity(Id(identity, "Id"), Text(identity, "Name"));
            var camera = session.GetProperty("Camera");
            var windows = new List<WindowPlacement>();
            foreach (var item in session.GetProperty("Windows").EnumerateArray())
            {
                if (windows.Count >= 10000) throw new InvalidDataException("Too many saved windows.");
                var rule = item.GetProperty("MatchRule"); var bounds = item.GetProperty("Bounds"); var point = bounds.GetProperty("Position"); var size = bounds.GetProperty("Size");
                var pin = item.GetProperty("PinState"); var profile = item.GetProperty("LaunchProfile");
                windows.Add(new(Id(item, "Id"), Id(item, "WorkspaceId"),
                    new(Text(rule, "ProcessName"), Optional(rule, "ExecutablePath"), Optional(rule, "WindowClass"), Optional(rule, "TitlePattern"), rule.GetProperty("Priority").GetInt32(), Optional(rule, "AdditionalIdentity")),
                    new(new(point.GetProperty("X").GetDouble(), point.GetProperty("Y").GetDouble()), new(size.GetProperty("Width").GetDouble(), size.GetProperty("Height").GetDouble())),
                    (SavedWindowState)item.GetProperty("State").GetInt32(),
                    pin.ValueKind == JsonValueKind.Null ? null : new(new(pin.GetProperty("Position").GetProperty("X").GetDouble(), pin.GetProperty("Position").GetProperty("Y").GetDouble()), Optional(pin, "MonitorId")),
                    item.GetProperty("AutoLaunch").GetBoolean(), profile.ValueKind == JsonValueKind.Null ? null : new(Id(profile, "Id"), Text(profile, "ExecutablePath"),
                        profile.GetProperty("Arguments").EnumerateArray().Select(argument => argument.GetString() ?? throw new InvalidDataException("Null argument.")), Optional(profile, "WorkingDirectory"), profile.GetProperty("IsEnabled").GetBoolean())));
            }
            var pins = new List<SavedMonitorPin>();
            foreach (var pin in root.GetProperty("MonitorPins").EnumerateArray())
            {
                if (pins.Count >= 10000) throw new InvalidDataException("Too many saved monitor pins.");
                var anchor = pin.GetProperty("Anchor"); var bounds = anchor.GetProperty("RelativeBounds");
                pins.Add(new(Id(pin, "WindowId"), new(Text(anchor, "MonitorId"), new(bounds.GetProperty("Left").GetInt32(), bounds.GetProperty("Top").GetInt32(), bounds.GetProperty("Right").GetInt32(), bounds.GetProperty("Bottom").GetInt32())), pin.GetProperty("Suspended").GetBoolean()));
            }
            return new(new(workspace, ReadCameras(camera), windows), pins);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not InvalidDataException) { throw new InvalidDataException("Saved layout is invalid.", error); }
    }
    public static string EncodeSettings(WorkspaceUserSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = JsonSerializer.Serialize(new
        {
            Version = 2, Modifiers = (int)value.Hotkey.Modifiers, value.Hotkey.VirtualKey, value.LaunchPolicy.MaxAttempts,
            RetryDelayTicks = value.LaunchPolicy.RetryDelay.Ticks, WindowWaitTicks = value.LaunchPolicy.WindowWaitTimeout.Ticks, value.AutoRestoreLastActive,
            Desktop = new
            {
                Hud = new { value.Desktop.Hud.Enabled, value.Desktop.Hud.MonitorId, VisibleForTicks = value.Desktop.Hud.VisibleFor.Ticks, FadeDurationTicks = value.Desktop.Hud.FadeDuration.Ticks },
                value.Desktop.Inertia, value.Desktop.ExcludedProcessNames, value.Desktop.ExcludedClassNames,
                value.Desktop.StartWithWindows, value.Desktop.StartInputOnLaunch
            }
        });
        ValidateSize(result); return result;
    }
    public static WorkspaceUserSettings DecodeSettings(string json)
    {
        try
        {
            ValidateSize(json); using var parsed = JsonDocument.Parse(json); var root = parsed.RootElement;
            var version = root.TryGetProperty("Version", out var savedVersion) ? savedVersion.GetInt32() : 1;
            if (version is not (1 or 2)) throw new InvalidDataException("Unsupported settings version.");
            var desktop = DesktopPreferences.Default;
            if (version == 2)
            {
                var saved = root.GetProperty("Desktop"); var hud = saved.GetProperty("Hud"); var inertia = saved.GetProperty("Inertia");
                desktop = new(new(hud.GetProperty("Enabled").GetBoolean(), Optional(hud, "MonitorId"),
                        TimeSpan.FromTicks(hud.GetProperty("VisibleForTicks").GetInt64()), TimeSpan.FromTicks(hud.GetProperty("FadeDurationTicks").GetInt64())),
                    new(inertia.GetProperty("Enabled").GetBoolean(), inertia.GetProperty("RetentionPerFrame").GetDouble(), inertia.GetProperty("StopSpeed").GetDouble()),
                    Strings(saved, "ExcludedProcessNames"), Strings(saved, "ExcludedClassNames"),
                    saved.GetProperty("StartWithWindows").GetBoolean(), saved.GetProperty("StartInputOnLaunch").GetBoolean());
            }
            return new(new((InputModifiers)root.GetProperty("Modifiers").GetInt32(), root.GetProperty("VirtualKey").GetUInt32()),
                new(root.GetProperty("MaxAttempts").GetInt32(), TimeSpan.FromTicks(root.GetProperty("RetryDelayTicks").GetInt64()), TimeSpan.FromTicks(root.GetProperty("WindowWaitTicks").GetInt64())), root.GetProperty("AutoRestoreLastActive").GetBoolean(), desktop);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { throw new InvalidDataException("Saved settings are invalid.", error); }
    }
    public static string[] DecodeArguments(string json)
    {
        ValidateSize(json); var arguments = JsonSerializer.Deserialize<string[]>(json) ?? throw new InvalidDataException("Missing argument list.");
        if (arguments.Any(argument => argument is null)) throw new InvalidDataException("Null argument."); return arguments;
    }
    private static void ValidateSize(string json) { if (Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new InvalidDataException("Saved data exceeds size limit."); }
    /// <summary>Accepts the legacy CameraState shape and the current PerMonitorCamera shape ({Fallback, Entries}).</summary>
    private static PerMonitorCamera ReadCameras(JsonElement camera)
    {
        if (camera.ValueKind != JsonValueKind.Object || !camera.TryGetProperty("Fallback", out var fallback))
            return new PerMonitorCamera(ReadCamera(camera));
        var result = new PerMonitorCamera(ReadCamera(fallback));
        if (camera.TryGetProperty("Entries", out var entries) && entries.ValueKind == JsonValueKind.Object)
            foreach (var entry in entries.EnumerateObject())
                result = result.With(entry.Name, ReadCamera(entry.Value));
        return result;
    }
    private static CameraState ReadCamera(JsonElement camera) =>
        new(new VirtualPoint(camera.GetProperty("Position").GetProperty("X").GetDouble(), camera.GetProperty("Position").GetProperty("Y").GetDouble()),
            camera.GetProperty("Zoom").GetDouble());
    private static Guid Id(JsonElement root, string name) => root.GetProperty(name).GetGuid();
    private static string Text(JsonElement root, string name) => root.GetProperty(name).GetString() ?? throw new InvalidDataException("Missing " + name);
    private static string? Optional(JsonElement root, string name) => root.GetProperty(name).ValueKind == JsonValueKind.Null ? null : Text(root, name);
    private static IEnumerable<string> Strings(JsonElement root, string name) => root.GetProperty(name).EnumerateArray()
        .Select(item => item.GetString() ?? throw new InvalidDataException("Null exclusion."));
}
