namespace InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

public sealed partial class SqliteWorkspaceStore
{
    private const int CurrentSchemaVersion = 2;
    private static readonly string[] Tables = ["Workspaces", "WindowPlacements", "WindowMatchRules", "LaunchProfiles", "MonitorPins", "ManualLayouts", "UserSettings", "RecoveryJournal", "MigrationMarkers"];
    private void InitializeSchema()
    {
        long version;
        using (var command = Command("PRAGMA user_version;")) version = (long)command.ExecuteScalar()!;
        if (version is not (0 or 1 or CurrentSchemaVersion)) throw new InvalidDataException("Unsupported workspace database schema; database was not replaced.");
        if (version == 0)
        {
            using (var count = Command("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';"))
                if ((long)count.ExecuteScalar()! != 0) throw new InvalidDataException("Unknown nonempty database schema; database was not replaced.");
            using var transaction = connection.BeginTransaction();
            using var command = Command(Schema + $"PRAGMA user_version={CurrentSchemaVersion};", transaction); command.ExecuteNonQuery(); transaction.Commit();
        }
        var tables = new HashSet<string>(StringComparer.Ordinal);
        using (var command = Command("SELECT name FROM sqlite_master WHERE type='table';"))
        using (var reader = command.ExecuteReader()) while (reader.Read()) tables.Add(reader.GetString(0));
        if (Tables.Any(table => !tables.Contains(table))) throw new InvalidDataException("Workspace schema is incomplete.");
        if (version == 1)
        {
            // Tables and payloads stay unchanged. The header fences older writers that would discard v2 preferences.
            using var transaction = connection.BeginTransaction();
            using var command = Command($"PRAGMA user_version={CurrentSchemaVersion};", transaction);
            command.ExecuteNonQuery(); transaction.Commit();
        }
    }
    private const string Schema = """
        CREATE TABLE Workspaces(Id TEXT PRIMARY KEY NOT NULL,Name TEXT NOT NULL,CameraX REAL NOT NULL,CameraY REAL NOT NULL,Zoom REAL NOT NULL,UpdatedUtc TEXT NOT NULL);
        CREATE TABLE WindowPlacements(Id TEXT PRIMARY KEY NOT NULL,WorkspaceId TEXT NOT NULL REFERENCES Workspaces(Id) ON DELETE CASCADE,Ordinal INTEGER NOT NULL,
          X REAL NOT NULL,Y REAL NOT NULL,Width REAL NOT NULL,Height REAL NOT NULL,State INTEGER NOT NULL,PinX REAL,PinY REAL,PinMonitorId TEXT,AutoLaunch INTEGER NOT NULL,UNIQUE(WorkspaceId,Ordinal));
        CREATE TABLE WindowMatchRules(WindowId TEXT PRIMARY KEY NOT NULL REFERENCES WindowPlacements(Id) ON DELETE CASCADE,
          ProcessName TEXT NOT NULL,ExecutablePath TEXT,WindowClass TEXT,TitlePattern TEXT,Priority INTEGER NOT NULL,AdditionalIdentity TEXT);
        CREATE TABLE LaunchProfiles(WindowId TEXT PRIMARY KEY NOT NULL REFERENCES WindowPlacements(Id) ON DELETE CASCADE,
          ProfileId TEXT NOT NULL,ExecutablePath TEXT NOT NULL,ArgumentsJson TEXT NOT NULL,WorkingDirectory TEXT,Enabled INTEGER NOT NULL);
        CREATE TABLE MonitorPins(WindowId TEXT PRIMARY KEY NOT NULL REFERENCES WindowPlacements(Id) ON DELETE CASCADE,
          MonitorId TEXT NOT NULL,LeftEdge INTEGER NOT NULL,TopEdge INTEGER NOT NULL,RightEdge INTEGER NOT NULL,BottomEdge INTEGER NOT NULL,Suspended INTEGER NOT NULL);
        CREATE TABLE ManualLayouts(Id TEXT PRIMARY KEY NOT NULL,WorkspaceId TEXT NOT NULL REFERENCES Workspaces(Id),Name TEXT NOT NULL,Payload TEXT NOT NULL,SavedUtc TEXT NOT NULL);
        CREATE TABLE UserSettings(Key TEXT PRIMARY KEY NOT NULL,Value TEXT NOT NULL);
        CREATE TABLE RecoveryJournal(Id INTEGER PRIMARY KEY CHECK(Id=1),Payload TEXT NOT NULL);
        CREATE TABLE MigrationMarkers(SourcePath TEXT PRIMARY KEY NOT NULL,SourceHash TEXT NOT NULL,ImportedUtc TEXT NOT NULL);
        """;
}
