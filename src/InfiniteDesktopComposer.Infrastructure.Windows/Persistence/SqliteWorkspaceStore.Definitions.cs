using System.Globalization;
using System.Text.Json;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;
using Microsoft.Data.Sqlite;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

public sealed partial class SqliteWorkspaceStore
{
    private void WriteDefinition(WorkspaceDefinition definition, SqliteTransaction transaction, CancellationToken token)
    {
        _ = WorkspaceDefinitionCodec.Encode(definition);
        var session = definition.Session; var workspaceId = session.Workspace.Id.ToString("D");
        using (var command = Command("INSERT INTO Workspaces(Id,Name,CameraX,CameraY,Zoom,UpdatedUtc) VALUES($id,$name,$x,$y,$zoom,$utc) ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name,CameraX=excluded.CameraX,CameraY=excluded.CameraY,Zoom=excluded.Zoom,UpdatedUtc=excluded.UpdatedUtc;", transaction,
            ("$id", workspaceId), ("$name", session.Workspace.Name), ("$x", session.Camera.Fallback.Position.X), ("$y", session.Camera.Fallback.Position.Y), ("$zoom", session.Camera.Fallback.Zoom), ("$utc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)))) command.ExecuteNonQuery();
        using (var command = Command("DELETE FROM MonitorCameras WHERE WorkspaceId=$id;", transaction, ("$id", workspaceId))) command.ExecuteNonQuery();
        foreach (var entry in session.Camera.Entries)
        {
            token.ThrowIfCancellationRequested();
            using (var command = Command("INSERT INTO MonitorCameras(WorkspaceId,MonitorKey,CameraX,CameraY,Zoom) VALUES($workspace,$key,$x,$y,$zoom);", transaction,
                ("$workspace", workspaceId), ("$key", entry.Key), ("$x", entry.Value.Position.X), ("$y", entry.Value.Position.Y), ("$zoom", entry.Value.Zoom))) command.ExecuteNonQuery();
        }
        using (var command = Command("DELETE FROM WindowPlacements WHERE WorkspaceId=$id;", transaction, ("$id", workspaceId))) command.ExecuteNonQuery();
        for (var ordinal = 0; ordinal < session.Windows.Count; ordinal++)
        {
            token.ThrowIfCancellationRequested();
            var window = session.Windows[ordinal]; var id = window.Id.ToString("D"); var bounds = window.Bounds;
            using (var command = Command("INSERT INTO WindowPlacements(Id,WorkspaceId,Ordinal,X,Y,Width,Height,State,PinX,PinY,PinMonitorId,AutoLaunch) VALUES($id,$workspace,$ordinal,$x,$y,$width,$height,$state,$pinx,$piny,$monitor,$auto);", transaction,
                ("$id", id), ("$workspace", workspaceId), ("$ordinal", ordinal), ("$x", bounds.Position.X), ("$y", bounds.Position.Y), ("$width", bounds.Size.Width), ("$height", bounds.Size.Height),
                ("$state", (int)window.State), ("$pinx", window.PinState?.Position.X), ("$piny", window.PinState?.Position.Y), ("$monitor", window.PinState?.MonitorId), ("$auto", window.AutoLaunch ? 1 : 0))) command.ExecuteNonQuery();
            var rule = window.MatchRule;
            using (var command = Command("INSERT INTO WindowMatchRules(WindowId,ProcessName,ExecutablePath,WindowClass,TitlePattern,Priority,AdditionalIdentity) VALUES($id,$process,$path,$class,$title,$priority,$identity);", transaction,
                ("$id", id), ("$process", rule.ProcessName), ("$path", rule.ExecutablePath), ("$class", rule.WindowClass), ("$title", rule.TitlePattern), ("$priority", rule.Priority), ("$identity", rule.AdditionalIdentity))) command.ExecuteNonQuery();
            if (window.LaunchProfile is { } profile)
            {
                using var command = Command("INSERT INTO LaunchProfiles(WindowId,ProfileId,ExecutablePath,ArgumentsJson,WorkingDirectory,Enabled) VALUES($id,$profile,$path,$args,$directory,$enabled);", transaction,
                    ("$id", id), ("$profile", profile.Id.ToString("D")), ("$path", profile.ExecutablePath), ("$args", JsonSerializer.Serialize(profile.Arguments)), ("$directory", profile.WorkingDirectory), ("$enabled", profile.IsEnabled ? 1 : 0));
                command.ExecuteNonQuery();
            }
        }
        foreach (var pin in definition.MonitorPins)
        {
            token.ThrowIfCancellationRequested(); var bounds = pin.Anchor.RelativeBounds;
            using var command = Command("INSERT INTO MonitorPins(WindowId,MonitorId,LeftEdge,TopEdge,RightEdge,BottomEdge,Suspended) VALUES($id,$monitor,$left,$top,$right,$bottom,$suspended);", transaction,
                ("$id", pin.WindowId.ToString("D")), ("$monitor", pin.Anchor.MonitorId), ("$left", bounds.Left), ("$top", bounds.Top), ("$right", bounds.Right), ("$bottom", bounds.Bottom), ("$suspended", pin.Suspended ? 1 : 0));
            command.ExecuteNonQuery();
        }
    }
    private WorkspaceDefinition ReadDefinition(Guid workspaceId)
    {
        WorkspaceIdentity workspace; PerMonitorCamera camera;
        using (var command = Command("SELECT Name,CameraX,CameraY,Zoom FROM Workspaces WHERE Id=$id;", null, ("$id", workspaceId.ToString("D"))))
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new KeyNotFoundException("Workspace does not exist.");
            workspace = new(workspaceId, reader.GetString(0));
            camera = new PerMonitorCamera(new CameraState(new VirtualPoint(reader.GetDouble(1), reader.GetDouble(2)), reader.GetDouble(3)));
        }
        using (var command = Command("SELECT MonitorKey,CameraX,CameraY,Zoom FROM MonitorCameras WHERE WorkspaceId=$id;", null, ("$id", workspaceId.ToString("D"))))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                camera = camera.With(reader.GetString(0), new CameraState(new VirtualPoint(reader.GetDouble(1), reader.GetDouble(2)), reader.GetDouble(3)));
        }
        var windows = new List<WindowPlacement>();
        using (var command = Command("""
            SELECT w.Id,w.X,w.Y,w.Width,w.Height,w.State,w.PinX,w.PinY,w.PinMonitorId,w.AutoLaunch,
              r.ProcessName,r.ExecutablePath,r.WindowClass,r.TitlePattern,r.Priority,r.AdditionalIdentity,
              p.ProfileId,p.ExecutablePath,p.ArgumentsJson,p.WorkingDirectory,p.Enabled
            FROM WindowPlacements w JOIN WindowMatchRules r ON r.WindowId=w.Id LEFT JOIN LaunchProfiles p ON p.WindowId=w.Id
            WHERE w.WorkspaceId=$workspace ORDER BY w.Ordinal;
            """, null, ("$workspace", workspaceId.ToString("D"))))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (windows.Count >= 10000) throw new InvalidDataException("Too many saved windows.");
                var rule = new WindowMatchRule(reader.GetString(10), Optional(reader, 11), Optional(reader, 12), Optional(reader, 13), checked((int)reader.GetInt64(14)), Optional(reader, 15));
                if (reader.IsDBNull(6) != reader.IsDBNull(7)) throw new InvalidDataException("Incomplete pin coordinates.");
                var pin = reader.IsDBNull(6) ? null : new PinState(new(reader.GetDouble(6), reader.GetDouble(7)), Optional(reader, 8));
                var profile = reader.IsDBNull(16) ? null : new LaunchProfile(Guid.Parse(reader.GetString(16)), reader.GetString(17), WorkspaceDefinitionCodec.DecodeArguments(reader.GetString(18)), Optional(reader, 19), Boolean(reader, 20));
                windows.Add(new(Guid.Parse(reader.GetString(0)), workspaceId, rule, new(new(reader.GetDouble(1), reader.GetDouble(2)), new(reader.GetDouble(3), reader.GetDouble(4))),
                    (SavedWindowState)checked((int)reader.GetInt64(5)), pin, Boolean(reader, 9), profile));
            }
        }
        using (var count = Command("SELECT COUNT(*) FROM WindowPlacements WHERE WorkspaceId=$workspace;", null, ("$workspace", workspaceId.ToString("D"))))
            if ((long)count.ExecuteScalar()! != windows.Count) throw new InvalidDataException("Saved window matching data is incomplete.");
        var pins = new List<SavedMonitorPin>();
        using (var command = Command("SELECT p.WindowId,p.MonitorId,p.LeftEdge,p.TopEdge,p.RightEdge,p.BottomEdge,p.Suspended FROM MonitorPins p JOIN WindowPlacements w ON w.Id=p.WindowId WHERE w.WorkspaceId=$workspace ORDER BY w.Ordinal;", null, ("$workspace", workspaceId.ToString("D"))))
        using (var reader = command.ExecuteReader()) while (reader.Read())
            pins.Add(new(Guid.Parse(reader.GetString(0)), new(reader.GetString(1), new(checked((int)reader.GetInt64(2)), checked((int)reader.GetInt64(3)), checked((int)reader.GetInt64(4)), checked((int)reader.GetInt64(5)))), Boolean(reader, 6)));
        return new(new(workspace, camera, windows), pins);
    }
    private static string? Optional(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
    private static bool Boolean(SqliteDataReader reader, int index) => reader.GetInt64(index) switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid stored boolean.") };
}
