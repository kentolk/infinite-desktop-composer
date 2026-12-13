using System.Text.Json;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Infrastructure.Windows.Persistence;
using Microsoft.Data.Sqlite;

namespace InfiniteDesktopComposer.Windows.Tests;

public sealed class SqliteWorkspaceStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static WorkspaceDefinition Definition(string name = "Space")
    {
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), name);
        var first = new WindowPlacement(Guid.NewGuid(), workspace.Id,
            new("fixture", @"C:\Apps\fixture.exe", "class A", "^Editor.*$", 27, "document#1"),
            new(new(-1200.25, 234.75), new(789.5, 456.25)), SavedWindowState.Normal,
            new(new(-1010.5, 123.25), "monitor-A"), false,
            new(Guid.NewGuid(), @"C:\Apps\fixture.exe", ["", "with spaces", "a\"b", "--literal=$(untouched)"], @"C:\Working Folder", true));
        var second = new WindowPlacement(Guid.NewGuid(), workspace.Id, new("other"), new(new(2500, -400), new(640, 480)), SavedWindowState.Minimized);
        return new(new(workspace, new CameraState(new(12345.75, -987.5), .75), [first, second], ComposerMode.Panning),
            [new(first.Id, new("monitor-A", new(30, 40, 819, 496)), false), new(second.Id, new("monitor-B", new(200, 100, 840, 580)), true)]);
    }

    [Fact]
    public async Task AllFieldsPinsProfilesSettingsAndLastActiveRoundtripAfterReopen()
    {
        using var temp = new Temp(); var expected = Definition();
        var settings = new WorkspaceUserSettings(new(InputModifiers.Alt | InputModifiers.Control, 0x70), new(2, TimeSpan.FromMilliseconds(1250), TimeSpan.FromSeconds(9.75)), false);
        await using (var store = new SqliteWorkspaceStore(temp.Database))
        {
            Assert.Empty(await store.ListAsync(Token));
            await store.SaveDefinitionAsync(expected, true, Token);
            await store.SaveSettingsAsync(settings, Token);
            Assert.Single(await store.ListAsync(Token));
            Assert.Equal(Json(expected), Json(await store.LoadDefinitionAsync(expected.Session.Workspace, Token)));
            Assert.Equal(ComposerMode.Normal, (await store.GetLastActiveAsync(Token))!.Mode);
            Assert.Equal(Json(settings), Json(await store.GetSettingsAsync(Token)));
        }
        await using var reopened = new SqliteWorkspaceStore(temp.Database);
        Assert.Equal(Json(expected), Json(await reopened.LoadDefinitionAsync(expected.Session.Workspace, Token)));
        Assert.Equal(expected.Session.Workspace.Id, (await reopened.GetLastActiveAsync(Token))!.Workspace.Id);
        Assert.Equal(Json(settings), Json(await reopened.GetSettingsAsync(Token)));
        using var connection = OpenRaw(temp.Database);
        using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM WindowPlacements";
        Assert.Equal(2L, command.ExecuteScalar());
    }

    [Fact]
    public async Task PerMonitorCamerasRoundtripThroughStoreAndLayouts()
    {
        using var temp = new Temp();
        var workspace = new WorkspaceIdentity(Guid.NewGuid(), "Monitors");
        var cameras = new PerMonitorCamera(new CameraState(new(10, 20), 1))
            .With("monitor-A", new CameraState(new(100, 200), 0.75))
            .With("monitor-B", new CameraState(new(-50.5, 60), 0.5));
        var definition = new WorkspaceDefinition(new(workspace, cameras, []), []);
        await using (var store = new SqliteWorkspaceStore(temp.Database))
        {
            await store.SaveDefinitionAsync(definition, true, Token);
            Assert.Equal(cameras, (await store.LoadDefinitionAsync(workspace, Token)).Session.Camera);
            var layout = new SavedLayout(Guid.NewGuid(), "Per-monitor", definition, DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
            await store.SaveLayoutAsync(layout, Token);
            var loaded = await store.GetLayoutAsync(layout.Id, Token);
            Assert.NotNull(loaded);
            Assert.Equal(Json(layout), Json(loaded));
        }
        await using var reopened = new SqliteWorkspaceStore(temp.Database);
        Assert.Equal(cameras, (await reopened.LoadDefinitionAsync(workspace, Token)).Session.Camera);
    }

    [Fact]
    public async Task LegacyCameraStatePayloadDecodesGracefully()
    {
        using var temp = new Temp();
        var layoutId = Guid.NewGuid(); var workspaceId = Guid.NewGuid();
        await using (var store = new SqliteWorkspaceStore(temp.Database)) { }
        const string legacy = """{"Session":{"Workspace":{"Id":"WORKSPACE","Name":"Legacy"},"Camera":{"Position":{"X":1.5,"Y":2.5},"Zoom":0.75},"Windows":[]},"MonitorPins":[]}""";
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        {
            command.CommandText = "INSERT INTO Workspaces(Id,Name,CameraX,CameraY,Zoom,UpdatedUtc) VALUES($workspace,'Legacy',0,0,1,'2026-12-13T00:00:00Z');" +
                "INSERT INTO ManualLayouts(Id,WorkspaceId,Name,Payload,SavedUtc) VALUES($id,$workspace,'Legacy',$payload,'2026-12-13T00:00:00Z');";
            command.Parameters.AddWithValue("$id", layoutId.ToString("D"));
            command.Parameters.AddWithValue("$workspace", workspaceId.ToString("D"));
            command.Parameters.AddWithValue("$payload", legacy.Replace("WORKSPACE", workspaceId.ToString("D")));
            command.ExecuteNonQuery();
        }
        await using var reopened = new SqliteWorkspaceStore(temp.Database);
        var layout = await reopened.GetLayoutAsync(layoutId, Token);
        Assert.NotNull(layout);
        Assert.Equal(new VirtualPoint(1.5, 2.5), layout!.Definition.Session.Camera.Fallback.Position);
        Assert.Equal(0.75, layout.Definition.Session.Camera.Fallback.Zoom);
        Assert.Empty(layout.Definition.Session.Camera.Entries);
    }

    [Fact]
    public async Task MultipleWorkspacesAndNamedLayoutsAreIndependentImmutableSnapshots()
    {
        using var temp = new Temp(); var first = Definition("First"); var second = Definition("Second");
        await using var store = new SqliteWorkspaceStore(temp.Database);
        Assert.Equal(Json(WorkspaceUserSettings.Default), Json(await store.GetSettingsAsync(Token)));
        await store.SaveDefinitionAsync(first, true, Token); await store.SaveDefinitionAsync(second, false, Token);
        Assert.Equal(first.Session.Workspace.Id, (await store.GetLastActiveAsync(Token))!.Workspace.Id);
        var layout = new SavedLayout(Guid.NewGuid(), "Morning layout", first, DateTimeOffset.Parse("2026-10-26T09:20:30+02:00"));
        await store.SaveLayoutAsync(layout, Token);
        await store.SaveDefinitionAsync(new(first.Session.WithCamera(new CameraState(new(0, 0), 1)), first.MonitorPins), false, Token);
        Assert.Equal(Json(layout), Json((await store.GetLayoutAsync(layout.Id, Token))!));
        Assert.Single(await store.ListLayoutsAsync(first.Session.Workspace.Id, Token));
        Assert.Empty(await store.ListLayoutsAsync(second.Session.Workspace.Id, Token));
        Assert.Null(await store.GetLayoutAsync(Guid.NewGuid(), Token));
        await store.ActivateAsync(second.Session.Workspace, Token);
        Assert.Equal(second.Session.Workspace.Id, (await store.GetLastActiveAsync(Token))!.Workspace.Id);
        Assert.Equal(2, (await store.ListAsync(Token)).Count);
    }

    [Fact]
    public async Task TransferAtomicallyClearsPinAndMonitorReturnButKeepsOtherMetadata()
    {
        using var temp = new Temp(); var source = Definition("Source"); var target = Definition("Target");
        await using var store = new SqliteWorkspaceStore(temp.Database);
        await store.SaveDefinitionAsync(source, true, Token); await store.SaveDefinitionAsync(target, false, Token);
        var moved = source.Session.Windows[0];
        Assert.Equal(WindowOperationStatus.Succeeded, (await store.TransferWindowAsync(source.Session.Workspace, target.Session.Workspace, moved.Id, Token)).Status);
        var afterSource = await store.LoadDefinitionAsync(source.Session.Workspace, Token);
        var afterTarget = await store.LoadDefinitionAsync(target.Session.Workspace, Token);
        Assert.DoesNotContain(afterSource.Session.Windows, window => window.Id == moved.Id);
        Assert.DoesNotContain(afterSource.MonitorPins, pin => pin.WindowId == moved.Id);
        Assert.DoesNotContain(afterTarget.MonitorPins, pin => pin.WindowId == moved.Id);
        var actual = Assert.Single(afterTarget.Session.Windows, window => window.Id == moved.Id);
        Assert.Equal(Json(moved.TransferTo(target.Session.Workspace)), Json(actual));
        Assert.Equal(WindowOperationStatus.NotFound, (await store.TransferWindowAsync(source.Session.Workspace, target.Session.Workspace, Guid.NewGuid(), Token)).Status);
        Assert.Equal(WindowOperationStatus.Succeeded, (await store.TransferWindowAsync(target.Session.Workspace, target.Session.Workspace, moved.Id, Token)).Status);
    }

    [Fact]
    public async Task OrdinarySavePreservesKnownMonitorMetadataForRetainedWindows()
    {
        using var temp = new Temp(); var definition = Definition();
        await using var store = new SqliteWorkspaceStore(temp.Database);
        await store.SaveDefinitionAsync(definition, true, Token);
        await store.SaveAsync(definition.Session.WithCamera(new CameraState(new(88, 99), 1.2)), Token);
        var actual = await store.LoadDefinitionAsync(definition.Session.Workspace, Token);
        Assert.Equal(Json(definition.MonitorPins), Json(actual.MonitorPins));
        Assert.Equal(new VirtualPoint(88, 99), actual.Session.Camera.Fallback.Position);
    }

    [Fact]
    public async Task MidTransactionFailureAndCancellationKeepPriorWorkspaceAndActiveSelection()
    {
        using var temp = new Temp(); var original = Definition();
        await using var store = new SqliteWorkspaceStore(temp.Database);
        await store.SaveDefinitionAsync(original, true, Token);
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER reject_test BEFORE INSERT ON WindowMatchRules WHEN NEW.ProcessName='explode' BEGIN SELECT RAISE(ABORT,'injected failure'); END;";
            command.ExecuteNonQuery();
        }
        var first = original.Session.Windows[0];
        var badWindow = new WindowPlacement(first.Id, first.WorkspaceId, new("explode"), first.Bounds, first.State, first.PinState, first.AutoLaunch, first.LaunchProfile);
        var bad = new WorkspaceDefinition(original.Session.WithWindow(badWindow), original.MonitorPins);
        await Assert.ThrowsAsync<SqliteException>(() => store.SaveDefinitionAsync(bad, true, Token));
        Assert.Equal(Json(original), Json(await store.LoadDefinitionAsync(original.Session.Workspace, Token)));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveDefinitionAsync(original, true, cancelled.Token));
        Assert.Equal(Json(original), Json(await store.LoadDefinitionAsync(original.Session.Workspace, Token)));
    }

    [Fact]
    public async Task TransferFailureRollsBackBothWorkspacesAndAllPinMetadata()
    {
        using var temp = new Temp(); var source = Definition("Source"); var target = Definition("Target");
        await using var store = new SqliteWorkspaceStore(temp.Database);
        await store.SaveDefinitionAsync(source, true, Token); await store.SaveDefinitionAsync(target, false, Token);
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        {
            command.CommandText = $"CREATE TRIGGER reject_transfer BEFORE INSERT ON WindowPlacements WHEN NEW.WorkspaceId='{target.Session.Workspace.Id:D}' BEGIN SELECT RAISE(ABORT,'injected transfer failure'); END;";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<SqliteException>(() => store.TransferWindowAsync(source.Session.Workspace, target.Session.Workspace, source.Session.Windows[0].Id, Token));
        Assert.Equal(Json(source), Json(await store.LoadDefinitionAsync(source.Session.Workspace, Token)));
        Assert.Equal(Json(target), Json(await store.LoadDefinitionAsync(target.Session.Workspace, Token)));
        Assert.Equal(source.Session.Workspace.Id, (await store.GetLastActiveAsync(Token))!.Workspace.Id);
    }

    [Fact]
    public async Task RecoveryTransactionFailureRetainsOriginalAndCorruptionFailsClosed()
    {
        using var temp = new Temp(); var original = Recovery();
        await using var store = new SqliteWorkspaceStore(temp.Database);
        await store.RecoveryJournal.WriteAsync(original, Token);
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        { command.CommandText = "CREATE TRIGGER reject_recovery BEFORE UPDATE ON RecoveryJournal BEGIN SELECT RAISE(ABORT,'injected recovery failure'); END;"; command.ExecuteNonQuery(); }
        await Assert.ThrowsAsync<SqliteException>(() => store.RecoveryJournal.WriteAsync(Empty(original), Token));
        Assert.Equal(Json(original), Json((await store.RecoveryJournal.ReadAsync(Token)).Document!));
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        { command.CommandText = "DROP TRIGGER reject_recovery; UPDATE RecoveryJournal SET Payload='{\"SchemaVersion\":99}' WHERE Id=1;"; command.ExecuteNonQuery(); }
        Assert.Equal(JournalReadKind.UnsupportedVersion, (await store.RecoveryJournal.ReadAsync(Token)).Kind);
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        { command.CommandText = "UPDATE RecoveryJournal SET Payload='broken' WHERE Id=1;"; command.ExecuteNonQuery(); }
        Assert.Equal(JournalReadKind.Unreadable, (await store.RecoveryJournal.ReadAsync(Token)).Kind);
    }

    [Fact]
    public async Task StoreLeaseIsExclusiveAndJournalViewDisposalDoesNotCloseStore()
    {
        using var temp = new Temp();
        await using (var store = new SqliteWorkspaceStore(temp.Database))
        {
            Assert.Throws<IOException>(() => new SqliteWorkspaceStore(temp.Database));
            await store.RecoveryJournal.DisposeAsync();
            var definition = Definition(); await store.SaveDefinitionAsync(definition, true, Token);
            Assert.Single(await store.ListAsync(Token));
        }
        await using var reopened = new SqliteWorkspaceStore(temp.Database);
        Assert.Single(await reopened.ListAsync(Token));
    }

    [Fact]
    public async Task RecoveryRoundtripAndCancelledWriteRetainBeforeImages()
    {
        using var temp = new Temp(); var original = Recovery();
        await using (var store = new SqliteWorkspaceStore(temp.Database))
        {
            Assert.Equal(JournalReadKind.Missing, (await store.RecoveryJournal.ReadAsync(Token)).Kind);
            await store.RecoveryJournal.WriteAsync(original, Token);
            Assert.Equal(Json(original), Json((await store.RecoveryJournal.ReadAsync(Token)).Document!));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RecoveryJournal.WriteAsync(Empty(original), cancelled.Token));
        }
        await using var reopened = new SqliteWorkspaceStore(temp.Database);
        Assert.Equal(Json(original), Json((await reopened.RecoveryJournal.ReadAsync(Token)).Document!));
    }

    [Fact]
    public async Task LegacyImportRetainsFileAndLeaseAndDoesNotResurrectResolvedEntries()
    {
        using var temp = new Temp(); var original = Recovery();
        await using (var legacy = new AtomicFileRecoveryJournal(temp.Legacy)) await legacy.WriteAsync(original, Token);
        var bytes = await File.ReadAllBytesAsync(temp.Legacy, Token);
        await using (var store = new SqliteWorkspaceStore(temp.Database, temp.Legacy))
        {
            Assert.Equal(Json(original), Json((await store.RecoveryJournal.ReadAsync(Token)).Document!));
            Assert.Throws<IOException>(() => new AtomicFileRecoveryJournal(temp.Legacy));
            await store.RecoveryJournal.WriteAsync(Empty(original), Token);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(temp.Legacy, Token));
        }
        await using var reopened = new SqliteWorkspaceStore(temp.Database, temp.Legacy);
        Assert.Empty((await reopened.RecoveryJournal.ReadAsync(Token)).Document!.PendingEntries);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(temp.Legacy, Token));
    }

    [Fact]
    public async Task ChangedLegacyAndDifferentPendingDatabaseRecoveryBlockWithoutOverwrite()
    {
        using var temp = new Temp(); var first = Recovery(); var other = Recovery();
        await using (var store = new SqliteWorkspaceStore(temp.Database)) await store.RecoveryJournal.WriteAsync(first, Token);
        await using (var legacy = new AtomicFileRecoveryJournal(temp.Legacy)) await legacy.WriteAsync(other, Token);
        Assert.Throws<InvalidDataException>(() => new SqliteWorkspaceStore(temp.Database, temp.Legacy));
        await using (var store = new SqliteWorkspaceStore(temp.Database))
            Assert.Equal(Json(first), Json((await store.RecoveryJournal.ReadAsync(Token)).Document!));

        using var second = new Temp();
        await using (var legacy = new AtomicFileRecoveryJournal(second.Legacy)) await legacy.WriteAsync(first, Token);
        await using (var store = new SqliteWorkspaceStore(second.Database, second.Legacy)) { }
        await using (var legacy = new AtomicFileRecoveryJournal(second.Legacy)) await legacy.WriteAsync(other, Token);
        Assert.Throws<InvalidDataException>(() => new SqliteWorkspaceStore(second.Database, second.Legacy));
        await using var unchanged = new SqliteWorkspaceStore(second.Database);
        Assert.Equal(Json(first), Json((await unchanged.RecoveryJournal.ReadAsync(Token)).Document!));
    }

    [Theory]
    [InlineData("broken")]
    [InlineData("{\"SchemaVersion\":99}")]
    public async Task BadLegacyBlocksAndKeepsBytesAndReleasesLeases(string content)
    {
        using var temp = new Temp(); await File.WriteAllTextAsync(temp.Legacy, content, Token);
        Assert.Throws<InvalidDataException>(() => new SqliteWorkspaceStore(temp.Database, temp.Legacy));
        Assert.Equal(content, await File.ReadAllTextAsync(temp.Legacy, Token));
        await using var legacy = new AtomicFileRecoveryJournal(temp.Legacy);
        Assert.NotEqual(JournalReadKind.Valid, (await legacy.ReadAsync(Token)).Kind);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(99)]
    [InlineData(0)]
    public void FutureOrUnknownNonemptySchemaIsNotReplaced(int version)
    {
        using var temp = new Temp();
        using (var raw = OpenRaw(temp.Database))
        using (var command = raw.CreateCommand())
        { command.CommandText = $"CREATE TABLE UnknownData(Value TEXT); PRAGMA user_version={version};"; command.ExecuteNonQuery(); }
        Assert.Throws<InvalidDataException>(() => new SqliteWorkspaceStore(temp.Database));
        using var verify = OpenRaw(temp.Database); using var read = verify.CreateCommand();
        read.CommandText = "PRAGMA user_version"; Assert.Equal((long)version, read.ExecuteScalar());
    }

    [Fact]
    public async Task VersionOneMigrationFencesOlderWritersAndPreservesEveryTableValue()
    {
        using var temp = new Temp(); var definition = Definition(); var recovery = Recovery();
        var layout = new SavedLayout(Guid.NewGuid(), "Migration snapshot", definition, DateTimeOffset.Parse("2026-10-26T12:00:00Z"));
        const string legacySettings = "{\"Modifiers\":3,\"VirtualKey\":112,\"MaxAttempts\":2,\"RetryDelayTicks\":12500000,\"WindowWaitTicks\":97500000,\"AutoRestoreLastActive\":false}";
        await using (var original = new SqliteWorkspaceStore(temp.Database))
        {
            await original.SaveDefinitionAsync(definition, true, Token);
            await original.SaveLayoutAsync(layout, Token);
            await original.RecoveryJournal.WriteAsync(recovery, Token);
        }
        using (var raw = OpenRaw(temp.Database))
        using (var seed = raw.CreateCommand())
        {
            seed.CommandText = "INSERT INTO UserSettings(Key,Value) VALUES('preferences',$payload); PRAGMA user_version=1;";
            seed.Parameters.AddWithValue("$payload", legacySettings); seed.ExecuteNonQuery();
        }
        var before = TableSnapshot(temp.Database);
        await using (var upgraded = new SqliteWorkspaceStore(temp.Database))
        {
            Assert.Equal(Json(definition), Json(await upgraded.LoadDefinitionAsync(definition.Session.Workspace, Token)));
            Assert.Equal(Json(layout), Json((await upgraded.GetLayoutAsync(layout.Id, Token))!));
            Assert.Equal(Json(recovery), Json((await upgraded.RecoveryJournal.ReadAsync(Token)).Document!));
            var settings = await upgraded.GetSettingsAsync(Token);
            Assert.Equal(112u, settings.Hotkey.VirtualKey); Assert.False(settings.AutoRestoreLastActive);
            Assert.False(settings.Desktop.StartWithWindows); Assert.False(settings.Desktop.StartInputOnLaunch);
        }
        Assert.Equal(3L, DatabaseVersion(temp.Database));
        Assert.Equal(before, TableSnapshot(temp.Database));
        await using (var reopened = new SqliteWorkspaceStore(temp.Database))
            Assert.Equal(definition.Session.Workspace.Id, (await reopened.GetLastActiveAsync(Token))!.Workspace.Id);
        Assert.Equal(3L, DatabaseVersion(temp.Database));
        Assert.Equal(before, TableSnapshot(temp.Database));
        // Phase 9's InitializeSchema accepts only 0 or 1, so this header rejects its writer before any settings read/save.
        Assert.False(DatabaseVersion(temp.Database) is 0 or 1);
    }

    [Fact]
    public void IncompleteVersionOneSchemaIsRejectedWithoutUpgradingItsHeader()
    {
        using var temp = new Temp();
        using (var raw = OpenRaw(temp.Database))
        using (var seed = raw.CreateCommand())
        {
            seed.CommandText = "CREATE TABLE Workspaces(Id TEXT); INSERT INTO Workspaces VALUES('preserve'); PRAGMA user_version=1;";
            seed.ExecuteNonQuery();
        }
        var before = TableSnapshot(temp.Database);
        Assert.Throws<InvalidDataException>(() => new SqliteWorkspaceStore(temp.Database));
        Assert.Equal(1L, DatabaseVersion(temp.Database));
        Assert.Equal(before, TableSnapshot(temp.Database));
        // Constructor failure released the file lease rather than leaving an unusable locked store.
        using var lease = new FileStream(temp.Database + ".lease", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static long DatabaseVersion(string path)
    {
        using var raw = OpenRaw(path); using var command = raw.CreateCommand();
        command.CommandText = "PRAGMA user_version"; return (long)command.ExecuteScalar()!;
    }

    private static string TableSnapshot(string path)
    {
        using var raw = OpenRaw(path);
        var schemas = new List<(string Name, string Sql)>();
        using (var command = raw.CreateCommand())
        {
            command.CommandText = "SELECT name,sql FROM sqlite_master WHERE type='table' ORDER BY name";
            using var reader = command.ExecuteReader();
            while (reader.Read()) schemas.Add((reader.GetString(0), reader.GetString(1)));
        }
        var tables = new List<object>();
        foreach (var schema in schemas)
        {
            var rows = new List<object?[]>(); using var command = raw.CreateCommand();
            command.CommandText = "SELECT * FROM \"" + schema.Name.Replace("\"", "\"\"") + "\" ORDER BY rowid";
            using var reader = command.ExecuteReader();
            while (reader.Read()) rows.Add(Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? null : reader.GetValue(index)).ToArray());
            tables.Add(new { schema.Name, schema.Sql, Rows = rows });
        }
        return Json(tables);
    }

    [Fact]
    public void CorruptDatabaseIsNeverRecreated()
    {
        using var temp = new Temp(); var bytes = System.Text.Encoding.UTF8.GetBytes("not a SQLite database");
        File.WriteAllBytes(temp.Database, bytes);
        Assert.Throws<InvalidDataException>(() => new SqliteWorkspaceStore(temp.Database));
        Assert.Equal(bytes, File.ReadAllBytes(temp.Database));
    }

    [Fact]
    public void DefinitionsValidateMonitorOwnershipDuplicatesAndSuspendState()
    {
        var definition = Definition(); var pin = definition.MonitorPins[0];
        Assert.Throws<ArgumentException>(() => new WorkspaceDefinition(definition.Session, [pin, pin]));
        Assert.Throws<ArgumentException>(() => new WorkspaceDefinition(definition.Session, [new(Guid.NewGuid(), pin.Anchor, true)]));
        Assert.Throws<ArgumentException>(() => new WorkspaceDefinition(definition.Session, [new(pin.WindowId, pin.Anchor, true)]));
        Assert.Throws<ArgumentException>(() => new SavedMonitorPin(Guid.Empty, pin.Anchor, false));
        Assert.Equal(ComposerMode.Normal, definition.Session.Mode);
    }

    private static RecoveryDocument Empty(RecoveryDocument original) => new(1, original.SessionId, original.WorkspaceId, original.CreatedUtc, original.OriginalCamera, []);
    private static RecoveryDocument Recovery()
    {
        var identity = new NativeWindowIdentity(Guid.NewGuid(), 1234, 100, 123456, 10, @"C:\Apps\fixture.exe", "Fixture");
        return new(1, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, new CameraState(new(123, -456), .5),
            [new(Guid.NewGuid(), identity, new(100, 200, 400, 500), new(0, 1, 0, 0, 0, 0, new(100, 200, 400, 500)), SavedWindowState.Normal)]);
    }
    private static SqliteConnection OpenRaw(string path) { var connection = new SqliteConnection($"Data Source={path};Pooling=False"); connection.Open(); return connection; }
    private sealed class Temp : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "IDC-sqlite-" + Guid.NewGuid().ToString("N"));
        public Temp() => Directory.CreateDirectory(directory);
        public string Database => Path.Combine(directory, "workspaces.sqlite");
        public string Legacy => Path.Combine(directory, "recovery-v1.json");
        public void Dispose() => Directory.Delete(directory, true);
    }
}
