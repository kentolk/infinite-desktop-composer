using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfiniteDesktopComposer.Application;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Persistence;
using InfiniteDesktopComposer.Domain;
using Microsoft.Data.Sqlite;

namespace InfiniteDesktopComposer.Infrastructure.Windows.Persistence;

/// <summary>One leased database; durable transactions precede native movement.</summary>
public sealed partial class SqliteWorkspaceStore : IWorkspacePersistence, IAsyncDisposable
{
    private readonly SqliteConnection connection;
    private readonly FileStream lease;
    private readonly AtomicFileRecoveryJournal? legacy;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool disposed;

    public SqliteWorkspaceStore(string absolutePath, string? legacyJournalPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        if (!Path.IsPathFullyQualified(absolutePath)) throw new ArgumentException("Database path must be absolute.", nameof(absolutePath));
        var path = Path.GetFullPath(absolutePath);
        if (legacyJournalPath is not null && (!Path.IsPathFullyQualified(legacyJournalPath) || StringComparer.OrdinalIgnoreCase.Equals(path, Path.GetFullPath(legacyJournalPath))))
            throw new ArgumentException("Legacy journal requires a separate absolute path.", nameof(legacyJournalPath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        lease = new(path + ".lease", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        connection = new(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 2 }.ToString());
        try
        {
            connection.Open();
            using (var command = Command("PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL; PRAGMA busy_timeout=2000;")) command.ExecuteNonQuery();
            InitializeSchema();
            if (legacyJournalPath is not null) { legacy = new(Path.GetFullPath(legacyJournalPath)); ImportLegacy(Path.GetFullPath(legacyJournalPath)); }
            RecoveryJournal = new JournalView(this);
        }
        catch (Exception error)
        {
            try { legacy?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            finally { try { connection.Dispose(); } finally { lease.Dispose(); } }
            if (error is SqliteException) throw new InvalidDataException("Workspace database cannot be safely opened.", error);
            throw;
        }
    }
    public IRecoveryJournal RecoveryJournal { get; }
    public Task<IReadOnlyList<WorkspaceIdentity>> ListAsync(CancellationToken cancellationToken) => RunAsync<IReadOnlyList<WorkspaceIdentity>>(() =>
    {
        var result = new List<WorkspaceIdentity>(); using var command = Command("SELECT Id,Name FROM Workspaces ORDER BY Name,Id;");
        using var reader = command.ExecuteReader(); while (reader.Read()) result.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1)));
        return result.AsReadOnly();
    }, cancellationToken);
    public Task<WorkspaceDefinition> LoadDefinitionAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken)
    { ArgumentNullException.ThrowIfNull(workspace); return RunAsync(() => ReadDefinition(workspace.Id), cancellationToken); }
    public async Task<WorkspaceSession> GetAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken)
        => (await LoadDefinitionAsync(workspace, cancellationToken).ConfigureAwait(false)).Session;
    public Task<WorkspaceSession?> GetLastActiveAsync(CancellationToken cancellationToken) => RunAsync(() =>
        Setting("last-active") is { } id ? ReadDefinition(Guid.Parse(id)).Session : null, cancellationToken);
    public Task SaveAsync(WorkspaceSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return RunAsync(() =>
        {
            var ids = session.Windows.Select(window => window.Id).ToHashSet();
            var pins = Exists(session.Workspace.Id) ? ReadDefinition(session.Workspace.Id).MonitorPins.Where(pin => ids.Contains(pin.WindowId)) : [];
            using var transaction = connection.BeginTransaction();
            WriteDefinition(new(session, pins), transaction, cancellationToken); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
        }, cancellationToken);
    }
    public Task SaveDefinitionAsync(WorkspaceDefinition definition, bool activate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition); _ = WorkspaceDefinitionCodec.Encode(definition);
        return RunAsync(() =>
        {
            using var transaction = connection.BeginTransaction(); WriteDefinition(definition, transaction, cancellationToken);
            if (activate) PutSetting("last-active", definition.Session.Workspace.Id.ToString("D"), transaction);
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
        }, cancellationToken);
    }
    public Task ActivateAsync(WorkspaceIdentity workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return RunAsync(() =>
        {
            if (!Exists(workspace.Id)) throw new KeyNotFoundException("Workspace does not exist.");
            using var transaction = connection.BeginTransaction(); PutSetting("last-active", workspace.Id.ToString("D"), transaction);
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
        }, cancellationToken);
    }
    public Task<WindowOperationResult> TransferWindowAsync(WorkspaceIdentity source, WorkspaceIdentity target, Guid windowId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(target);
        if (windowId == Guid.Empty) throw new ArgumentException("Empty window identity.", nameof(windowId));
        return RunAsync(() =>
        {
            if (!Exists(source.Id) || !Exists(target.Id)) return new WindowOperationResult(windowId, WindowOperationStatus.NotFound);
            var from = ReadDefinition(source.Id); var window = from.Session.Windows.SingleOrDefault(window => window.Id == windowId);
            if (window is null) return new(windowId, WindowOperationStatus.NotFound);
            if (source.Id == target.Id) return new(windowId, WindowOperationStatus.Succeeded);
            var to = ReadDefinition(target.Id);
            var changedFrom = new WorkspaceDefinition(new(from.Session.Workspace, from.Session.Camera, from.Session.Windows.Where(item => item.Id != windowId)), from.MonitorPins.Where(pin => pin.WindowId != windowId));
            var changedTo = new WorkspaceDefinition(new(to.Session.Workspace, to.Session.Camera, to.Session.Windows.Append(window.TransferTo(to.Session.Workspace))), to.MonitorPins);
            using var transaction = connection.BeginTransaction(); WriteDefinition(changedFrom, transaction, cancellationToken); WriteDefinition(changedTo, transaction, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); return new(windowId, WindowOperationStatus.Succeeded);
        }, cancellationToken);
    }
    public Task<IReadOnlyList<SavedLayout>> ListLayoutsAsync(Guid workspaceId, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<SavedLayout>>(() =>
    {
        var result = new List<SavedLayout>(); using var command = Command("SELECT Id,Name,Payload,SavedUtc FROM ManualLayouts WHERE WorkspaceId=$id ORDER BY SavedUtc,Id;", null, ("$id", workspaceId.ToString("D")));
        using var reader = command.ExecuteReader(); while (reader.Read()) result.Add(ReadLayout(reader)); return result.AsReadOnly();
    }, cancellationToken);
    public Task<SavedLayout?> GetLayoutAsync(Guid layoutId, CancellationToken cancellationToken) => RunAsync(() =>
    {
        using var command = Command("SELECT Id,Name,Payload,SavedUtc FROM ManualLayouts WHERE Id=$id;", null, ("$id", layoutId.ToString("D")));
        using var reader = command.ExecuteReader(); return reader.Read() ? ReadLayout(reader) : null;
    }, cancellationToken);
    private static SavedLayout ReadLayout(SqliteDataReader reader) => new(Guid.Parse(reader.GetString(0)), reader.GetString(1), WorkspaceDefinitionCodec.Decode(reader.GetString(2)), DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture));
    public Task SaveLayoutAsync(SavedLayout layout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout); var payload = WorkspaceDefinitionCodec.Encode(layout.Definition);
        return RunAsync(() =>
        {
            using var transaction = connection.BeginTransaction();
            using var command = Command("INSERT INTO ManualLayouts(Id,WorkspaceId,Name,Payload,SavedUtc) VALUES($id,$workspace,$name,$payload,$utc) ON CONFLICT(Id) DO UPDATE SET WorkspaceId=excluded.WorkspaceId,Name=excluded.Name,Payload=excluded.Payload,SavedUtc=excluded.SavedUtc;", transaction,
                ("$id", layout.Id.ToString("D")), ("$workspace", layout.Definition.Session.Workspace.Id.ToString("D")), ("$name", layout.Name), ("$payload", payload), ("$utc", layout.SavedUtc.ToString("O", CultureInfo.InvariantCulture)));
            command.ExecuteNonQuery(); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
        }, cancellationToken);
    }
    public Task<WorkspaceUserSettings> GetSettingsAsync(CancellationToken cancellationToken) => RunAsync(() => Setting("preferences") is { } json ? WorkspaceDefinitionCodec.DecodeSettings(json) : WorkspaceUserSettings.Default, cancellationToken);
    public Task SaveSettingsAsync(WorkspaceUserSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings); var payload = WorkspaceDefinitionCodec.EncodeSettings(settings);
        return RunAsync(() =>
        {
            using var transaction = connection.BeginTransaction(); PutSetting("preferences", payload, transaction); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
        }, cancellationToken);
    }
    private Task RunAsync(Action action, CancellationToken token) => RunAsync<object?>(() => { action(); return null; }, token);
    private Task<T> RunAsync<T>(Func<T> action, CancellationToken token) => Task.Run(async () =>
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested(); return action(); }
        finally { gate.Release(); }
    }, token);
    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand(); command.CommandText = sql; command.Transaction = transaction; command.CommandTimeout = 2;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value); return command;
    }
    private bool Exists(Guid id) { using var command = Command("SELECT 1 FROM Workspaces WHERE Id=$id;", null, ("$id", id.ToString("D"))); return command.ExecuteScalar() is not null; }
    private string? Setting(string key) { using var command = Command("SELECT Value FROM UserSettings WHERE Key=$key;", null, ("$key", key)); return command.ExecuteScalar() as string; }
    private void PutSetting(string key, string value, SqliteTransaction transaction)
    {
        using var command = Command("INSERT INTO UserSettings(Key,Value) VALUES($key,$value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value;", transaction, ("$key", key), ("$value", value)); command.ExecuteNonQuery();
    }
    private void ImportLegacy(string path)
    {
        var read = legacy!.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (read.Kind is JournalReadKind.Unreadable or JournalReadKind.UnsupportedVersion || read.Kind == JournalReadKind.Valid && read.Document is null) throw new InvalidDataException("Legacy recovery cannot be safely migrated: " + read.Message);
        var hash = File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "missing";
        using (var command = Command("SELECT SourceHash FROM MigrationMarkers WHERE SourcePath=$path;", null, ("$path", path)))
            if (command.ExecuteScalar() is string previous)
            { if (!StringComparer.Ordinal.Equals(previous, hash)) throw new InvalidDataException("Legacy recovery changed after migration; resolve its obligations first."); return; }
        var current = ReadJournal();
        if (current.Kind is JournalReadKind.Unreadable or JournalReadKind.UnsupportedVersion) throw new InvalidDataException("SQLite recovery is unreadable; migration is blocked.");
        using var transaction = connection.BeginTransaction();
        if (read.Document is { } imported)
        {
            if (current.Document is { PendingEntries.Count: > 0 } existing)
            { if (imported.PendingEntries.Count > 0 && EncodeRecovery(existing) != EncodeRecovery(imported)) throw new InvalidDataException("SQLite and legacy recovery have different pending obligations."); }
            else WriteJournal(imported, transaction);
        }
        using (var marker = Command("INSERT INTO MigrationMarkers(SourcePath,SourceHash,ImportedUtc) VALUES($path,$hash,$utc);", transaction, ("$path", path), ("$hash", hash), ("$utc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)))) marker.ExecuteNonQuery();
        transaction.Commit();
    }
    private static string EncodeRecovery(RecoveryDocument document)
    {
        var json = JsonSerializer.Serialize(document);
        if (Encoding.UTF8.GetByteCount(json) > AtomicFileRecoveryJournal.MaximumDocumentBytes) throw new InvalidDataException("Recovery document exceeds size limit.");
        using var parsed = JsonDocument.Parse(json); _ = AtomicFileRecoveryJournal.Decode(parsed.RootElement); return json;
    }
    private JournalReadResult ReadJournal()
    {
        using var command = Command("SELECT Payload FROM RecoveryJournal WHERE Id=1;");
        if (command.ExecuteScalar() is not string payload) return new(JournalReadKind.Missing, null);
        try
        {
            if (Encoding.UTF8.GetByteCount(payload) > AtomicFileRecoveryJournal.MaximumDocumentBytes) throw new InvalidDataException("Recovery document exceeds size limit.");
            using var json = JsonDocument.Parse(payload);
            if (json.RootElement.GetProperty("SchemaVersion").GetInt32() != 1) return new(JournalReadKind.UnsupportedVersion, null, "Unsupported recovery schema.");
            return new(JournalReadKind.Valid, AtomicFileRecoveryJournal.Decode(json.RootElement));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return new(JournalReadKind.Unreadable, null, error.Message); }
    }
    private void WriteJournal(RecoveryDocument document, SqliteTransaction transaction)
    {
        using var command = Command("INSERT INTO RecoveryJournal(Id,Payload) VALUES(1,$payload) ON CONFLICT(Id) DO UPDATE SET Payload=excluded.Payload;", transaction, ("$payload", EncodeRecovery(document))); command.ExecuteNonQuery();
    }
    private sealed class JournalView(SqliteWorkspaceStore owner) : IRecoveryJournal
    {
        public Task<JournalReadResult> ReadAsync(CancellationToken cancellationToken) => owner.RunAsync(owner.ReadJournal, cancellationToken);
        public Task WriteAsync(RecoveryDocument document, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(document); _ = EncodeRecovery(document);
            return owner.RunAsync(() =>
            {
                using var transaction = owner.connection.BeginTransaction(); owner.WriteJournal(document, transaction); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
            }, cancellationToken);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return; disposed = true;
            try { connection.Dispose(); }
            finally { try { if (legacy is not null) await legacy.DisposeAsync().ConfigureAwait(false); } finally { lease.Dispose(); } }
        }
        finally { gate.Release(); }
    }
}
