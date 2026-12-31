using Microsoft.Data.Sqlite;

namespace MedalSync.Library;

/// <param name="KeepBackup">
/// The library being replaced may hold entries that exist nowhere else (<c>launch --replace-local-library</c>,
/// <c>repair</c>, <c>relocate</c>). Its backup then goes to a folder that is never pruned automatically.
/// </param>
internal sealed record RestoreOptions(
    string ExpectedAccountId,
    string BackupDirectory,
    int BackupsToKeep = 10,
    bool AllowEmptyReplacement = false,
    bool KeepBackup = false,
    string? ExpectedCurrentDigest = null,
    CaptureChange? RecordingFolderChange = null);

internal sealed record CaptureChange(string Expected, string Destination);

internal sealed record RestoreResult(bool Changed, string? BackupPath, string Digest, int Contents, int DeletedContents, int Counts);

/// <summary>
/// Replaces the library tables of a stopped Medal database with a snapshot.
/// One transaction: everything is verified before commit, or nothing changes.
/// Device settings are preserved except for an explicitly requested capture folder change.
/// </summary>
internal static class LibraryRestorer
{
    private const string InUseMessage = "Another program is using the Medal library. Quit Medal from its tray icon and try again. Nothing was changed.";

    /// <param name="afterBackup">Tests only: runs with the backup's path between the backup and the write lock.</param>
    public static RestoreResult Restore(string databasePath, LibrarySnapshot snapshot, RestoreOptions options, DateTimeOffset now,
        Action<string>? afterBackup = null)
    {
        if (snapshot.AccountId != options.ExpectedAccountId)
        {
            throw new IncompatibleLibraryException(
                $"The snapshot belongs to Medal account {snapshot.AccountId}, but this PC's library is account {options.ExpectedAccountId}. Nothing was changed.");
        }
        RequireNoOtherProcess(databasePath);
        using var connection = LibraryDatabase.OpenReadWrite(databasePath);
        RequireNoOtherUsers(connection);
        var schema = MedalSchema.Read(connection);
        MedalSchema.RequireSupported(schema, databasePath);
        snapshot = MedalSchema.ConvertSnapshot(snapshot, schema.UserVersion, schema.Fingerprint);
        if (schema.Fingerprint != snapshot.SchemaFingerprint || schema.UserVersion != snapshot.SchemaVersion)
        {
            throw new IncompatibleLibraryException(
                "The snapshot was taken from a Medal schema this Medal Sync build cannot convert to this PC's. Check for a Medal Sync update. Nothing was changed.");
        }
        RequireCompatibleSnapshot(snapshot, schema);

        string digest = snapshot.Digest();
        string current;
        int currentContents;
        using (var read = connection.BeginTransaction(deferred: true))
        {
            var existing = LibraryDatabase.ReadSnapshot(connection, read, options.ExpectedAccountId, schema);
            current = existing.Digest();
            RequireExpectedDigest(options.ExpectedCurrentDigest, current);
            currentContents = existing.RowCount("contents");
        }
        if (current == digest && options.RecordingFolderChange is null)
        {
            return new RestoreResult(false, null, digest, snapshot.RowCount("contents"),
                snapshot.RowCount("deleted_contents"), snapshot.RowCount("content_counts"));
        }
        if (snapshot.RowCount("contents") == 0 && currentContents > 0 && !options.AllowEmptyReplacement)
        {
            throw new UnsafeOperationException(
                $"The snapshot has no library entries but this PC has {currentContents}. An empty snapshot is never applied implicitly. Nothing was changed.");
        }

        string backup = options.KeepBackup
            ? DatabaseBackup.CreateKept(connection, options.BackupDirectory, options.ExpectedAccountId, now)
            : DatabaseBackup.Create(connection, options.BackupDirectory, options.ExpectedAccountId, now);
        afterBackup?.Invoke(backup);
        using (var write = connection.BeginTransaction(deferred: false))
        {
            // The backup runs outside the write transaction. Recheck under the write lock so a concurrent
            // writer cannot slip in between the check and replacement. Always: a row written meanwhile may be
            // missing from the backup, and the replacement would delete it.
            RequireExpectedDigest(options.ExpectedCurrentDigest ?? current,
                LibraryDatabase.ReadSnapshot(connection, write, options.ExpectedAccountId, schema).Digest());
            if (current != digest)
            {
                string devices = LibraryDatabase.DeviceSettingsDigest(connection, write);
                Replace(connection, write, snapshot);
                Verify(connection, write, snapshot, schema, digest, devices);
            }
            if (options.RecordingFolderChange is { } change)
                CaptureFolderSetting.Change(connection, write, change.Expected, change.Destination);
            write.Commit();
        }
        LibraryDatabase.Execute(connection, null, "PRAGMA wal_checkpoint(TRUNCATE)");
        DatabaseBackup.Prune(options.BackupDirectory, options.ExpectedAccountId, options.BackupsToKeep);
        return new RestoreResult(true, backup, digest, snapshot.RowCount("contents"),
            snapshot.RowCount("deleted_contents"), snapshot.RowCount("content_counts"));
    }

    private static void RequireExpectedDigest(string? expected, string actual)
    {
        if (expected is not null && actual != expected)
            throw new UnsafeOperationException("The Medal library changed since planning. Its database was not changed; review the operation again with Medal quit.");
    }

    /// <summary>
    /// SQLite keeps the database file open for as long as a connection exists,
    /// even an idle one, so an exclusive open fails while Medal has the library
    /// open at all. Retries ride out a brief scan by antivirus or the indexer.
    /// </summary>
    private static void RequireNoOtherProcess(string databasePath)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var probe = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.None);
                return;
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                if (attempt == 5) throw new UnsafeOperationException(InUseMessage);
                Thread.Sleep(TimeSpan.FromMilliseconds(250));
            }
        }
    }

    /// <summary>
    /// A truncating checkpoint reports "busy" when another connection is inside a
    /// transaction: a second check that also covers a connection opened just
    /// after the exclusive probe.
    /// </summary>
    private static void RequireNoOtherUsers(SqliteConnection connection)
    {
        try
        {
            using var command = MedalSchema.Command(connection, null, "PRAGMA wal_checkpoint(TRUNCATE)");
            using var reader = command.ExecuteReader();
            if (reader.Read() && reader.GetInt64(0) != 0) throw new UnsafeOperationException(InUseMessage);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            throw new UnsafeOperationException(InUseMessage);
        }
    }

    private static void RequireCompatibleSnapshot(LibrarySnapshot snapshot, SchemaInfo schema)
    {
        foreach (var table in snapshot.Tables)
        {
            if (!table.Columns.SequenceEqual(schema.Columns[table.Name]))
            {
                throw new IncompatibleLibraryException($"The snapshot's {table.Name} columns do not match this library. Nothing was changed.");
            }
        }
        if (!MedalSchema.HasExpectedCounterDefinitions(snapshot, schema.UserVersion))
        {
            throw new IncompatibleLibraryException("The snapshot's counter definitions version is missing or unsupported. Nothing was changed.");
        }
    }

    private static void Replace(SqliteConnection connection, SqliteTransaction transaction, LibrarySnapshot snapshot)
    {
        // Clear the shared tables before inserting. The snapshot's counters go
        // in last so the contents insert triggers cannot increment them twice.
        foreach (string table in MedalSchema.LibraryTables)
        {
            LibraryDatabase.Execute(connection, transaction, $"DELETE FROM {MedalSchema.Quote(table)}");
        }
        if (snapshot.SchemaVersion == 6)
        {
            // These are derived from metadata. Clear any stale entries and let
            // Medal's own insert triggers rebuild them in the same transaction.
            LibraryDatabase.Execute(connection, transaction, "DELETE FROM content_tag_counts; DELETE FROM content_user_tags;");
        }
        foreach (string table in MedalSchema.LibraryTables) Insert(connection, transaction, snapshot.Table(table));
    }

    internal static void Insert(SqliteConnection connection, SqliteTransaction transaction, TableSnapshot table)
    {
        string? json = MedalSchema.JsonColumn(table.Name);
        var names = table.Columns.Select(MedalSchema.Quote);
        var values = table.Columns.Select((c, i) => c == json ? $"jsonb($p{i})" : $"$p{i}");
        using var command = MedalSchema.Command(connection, transaction,
            $"INSERT INTO {MedalSchema.Quote(table.Name)} ({string.Join(", ", names)}) VALUES ({string.Join(", ", values)})");
        var parameters = table.Columns.Select((_, i) => command.Parameters.Add($"$p{i}", SqliteType.Text)).ToArray();
        command.Prepare();
        foreach (var row in table.Rows)
        {
            for (int i = 0; i < row.Count; i++)
            {
                (parameters[i].SqliteType, parameters[i].Value) = Bind(row[i], table.Columns[i] == json, table.Name, table.Columns[i]);
            }
            command.ExecuteNonQuery();
        }
    }

    private static (SqliteType Type, object Value) Bind(Cell? cell, bool isJson, string table, string column) => cell switch
    {
        null => (SqliteType.Text, DBNull.Value),
        IntegerCell n when !isJson => (SqliteType.Integer, n.Value),
        TextCell t when !isJson => (SqliteType.Text, t.Value),
        JsonbCell j when isJson => (SqliteType.Text, j.Json),
        _ => throw new InvalidDataException($"{table}.{column} cannot hold {cell.GetType().Name}."),
    };

    private static void Verify(SqliteConnection connection, SqliteTransaction transaction, LibrarySnapshot snapshot,
        SchemaInfo schema, string digest, string devicesBefore)
    {
        var written = LibraryDatabase.ReadSnapshot(connection, transaction, snapshot.AccountId, schema);
        if (written.Digest() != digest)
        {
            throw new InvalidDataException("The restored library does not read back identically to the snapshot. The change was rolled back.");
        }
        if (LibraryDatabase.DeviceSettingsDigest(connection, transaction) != devicesBefore)
        {
            throw new InvalidDataException("Device settings changed during the restore. The change was rolled back.");
        }
        string integrity = MedalSchema.Scalar<string>(connection, transaction, "PRAGMA integrity_check");
        if (integrity != "ok") throw new InvalidDataException($"The restored library failed its integrity check ({integrity}). The change was rolled back.");
    }
}
