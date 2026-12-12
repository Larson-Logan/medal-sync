using System.Text.Json;
using MedalSync.Library;
using MedalSync.Util;
using Microsoft.Data.Sqlite;

namespace MedalSync.Session;

/// <summary>The local Medal database, read and restored through the library adapter.</summary>
/// <param name="captureFolder">
/// The clip-drive folder Medal must record into. A restore points Medal's clip folder setting back at it, with a
/// verified backup, when Medal was left recording somewhere else (for example the local copy behind the drive).
/// </param>
internal sealed class SqliteLocalLibrary(string databasePath, string accountId, string backupDirectory, IClock clock,
    string? captureFolder = null, WindowsPath? sharedCapture = null, WindowsPath? directCapture = null) : ILocalLibrary
{
    public string AccountId { get; } = accountId;

    public LibrarySnapshot Read()
    {
        if (directCapture is null) return LibraryDatabase.ReadSnapshot(databasePath, AccountId);
        var (snapshot, capture) = ReadDeviceSnapshot();
        return Rebase(snapshot, capture, sharedCapture);
    }

    public bool MatchesLocalProjection(LibrarySnapshot snapshot)
    {
        if (directCapture is null) return false;
        var (local, capture) = ReadDeviceSnapshot();
        snapshot = MedalSchema.ConvertSnapshot(snapshot, local.SchemaVersion, local.SchemaFingerprint);
        // The projection can lose the shared spelling of a path on the round trip. An exact
        // local match still proves the DB contains only the committed library.
        return capture is not null && local.Digest() == Rebase(snapshot, sharedCapture, capture).Digest();
    }

    private (LibrarySnapshot Snapshot, WindowsPath? Capture) ReadDeviceSnapshot()
    {
        using var connection = LibraryDatabase.OpenReadOnly(databasePath);
        using var transaction = connection.BeginTransaction(deferred: true);
        var schema = MedalSchema.Read(connection, transaction);
        MedalSchema.RequireSupported(schema, databasePath);
        var snapshot = LibraryDatabase.ReadSnapshot(connection, transaction, AccountId, schema);
        // A reviewed storage migration may pick a new local folder. Read the paths under
        // the existing device setting so launch can still recognize the shared snapshot.
        if (sharedCapture is not null && WindowsPath.TryParse(ReadCaptureFolder(connection, transaction), out var capture, out _)
            && capture.Segments.Count > 0 && !capture.Root.StartsWith(@"\\", StringComparison.Ordinal)
            && !capture.IsWithin(sharedCapture) && !sharedCapture.IsWithin(capture))
            return (snapshot, capture);
        return (snapshot, null);
    }

    public RestoreResult Restore(LibrarySnapshot snapshot, bool allowEmptyReplacement = false, bool keepBackup = false)
    {
        CaptureChange? recordingFolderChange = null;
        if (directCapture is not null && CaptureFolder() is { } original
            && !WindowsPath.Parse(original).Equals(directCapture))
            recordingFolderChange = new CaptureChange(original, directCapture.Display);
        var dropped = DroppedBy(snapshot);
        var result = LibraryRestorer.Restore(databasePath, Rebase(snapshot, sharedCapture, directCapture),
            new RestoreOptions(AccountId, backupDirectory, AllowEmptyReplacement: allowEmptyReplacement, KeepBackup: keepBackup,
                RecordingFolderChange: recordingFolderChange), clock.Now);
        RecordDropped(dropped);
        if (captureFolder is not null && CaptureFolder() is { } current
            && !WindowsPath.Parse(current).Equals(WindowsPath.Parse(captureFolder)))
        {
            if (!result.Changed)
            {
                using var connection = LibraryDatabase.OpenReadOnly(databasePath);
                DatabaseBackup.Create(connection, backupDirectory, AccountId, clock.Now);
            }
            CaptureFolderSetting.Change(databasePath, current, captureFolder);
        }
        return result;
    }

    /// <summary>
    /// Kept with this PC's library backups, never in Medal's folder. Written after every session restore,
    /// so it always describes the rows Medal Sync last put in the database.
    /// </summary>
    private string DroppedPath => Path.Combine(backupDirectory, $"dropped-columns-{AccountId}.json");

    public IReadOnlyCollection<string> DroppedColumns()
    {
        if (!File.Exists(DroppedPath)) return [];
        try
        {
            return Json.ReadFile<DroppedColumnsFile>(DroppedPath, "Dropped library columns") is { Format: 1, Columns: { } columns }
                ? columns : [];
        }
        catch (InvalidDataException)
        {
            return []; // Lift then falls back to inferring the dropped columns from the data.
        }
    }

    private IReadOnlyList<string> DroppedBy(LibrarySnapshot snapshot)
    {
        using var connection = LibraryDatabase.OpenReadOnly(databasePath);
        var schema = MedalSchema.Read(connection);
        return MedalSchema.DroppedColumns(snapshot, schema.UserVersion, schema.Fingerprint);
    }

    private void RecordDropped(IReadOnlyList<string> dropped)
    {
        if (dropped.Count == 0)
        {
            if (File.Exists(DroppedPath)) File.Delete(DroppedPath);
            return;
        }
        Directory.CreateDirectory(backupDirectory);
        AtomicFile.Replace(DroppedPath, Json.Serialize(new DroppedColumnsFile(1, dropped)));
    }

    private sealed record DroppedColumnsFile(int Format, IReadOnlyList<string> Columns);

    private static LibrarySnapshot Rebase(LibrarySnapshot snapshot, WindowsPath? from, WindowsPath? to)
    {
        if (from is null || to is null) return snapshot;
        var moves = ReferenceRelocation.Plan(snapshot, from, to);
        return moves.Count == 0 ? snapshot : ReferenceRelocation.Apply(snapshot, moves);
    }

    public string? CaptureFolder()
    {
        using var connection = LibraryDatabase.OpenReadOnly(databasePath);
        return ReadCaptureFolder(connection, null);
    }

    private static string? ReadCaptureFolder(SqliteConnection connection, SqliteTransaction? transaction)
    {
        string? json = LibraryDatabase.ReadSetting(connection, transaction, "ClipFolder");
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.String ? document.RootElement.GetString() : null;
    }
}
