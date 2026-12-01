using System.Text.Json;
using MedalSync.Library;
using MedalSync.Util;
using Microsoft.Data.Sqlite;

namespace MedalSync.Session;

/// <summary>The local Medal database, read and restored through the library adapter.</summary>
internal sealed class SqliteLocalLibrary(string databasePath, string accountId, string backupDirectory, IClock clock,
    string? cloudCaptureFolder = null, WindowsPath? sharedCapture = null, WindowsPath? directCapture = null) : ILocalLibrary
{
    public string AccountId { get; } = accountId;

    public LibrarySnapshot Read()
    {
        if (directCapture is null) return LibraryDatabase.ReadSnapshot(databasePath, AccountId);
        using var connection = LibraryDatabase.OpenReadOnly(databasePath);
        using var transaction = connection.BeginTransaction(deferred: true);
        var schema = MedalSchema.Read(connection, transaction);
        MedalSchema.RequireSupported(schema, databasePath);
        var snapshot = LibraryDatabase.ReadSnapshot(connection, transaction, AccountId, schema);
        return WindowsPath.TryParse(ReadCaptureFolder(connection, transaction), out var capture, out _) && capture.Equals(directCapture)
            ? Rebase(snapshot, directCapture, sharedCapture) : snapshot;
    }

    public RestoreResult Restore(LibrarySnapshot snapshot, bool allowEmptyReplacement = false, bool keepBackup = false)
    {
        CaptureChange? recordingFolderChange = null;
        if (directCapture is not null && CaptureFolder() is { } original
            && !WindowsPath.Parse(original).Equals(directCapture))
            recordingFolderChange = new CaptureChange(original, directCapture.Display);
        var result = LibraryRestorer.Restore(databasePath, Rebase(snapshot, sharedCapture, directCapture),
            new RestoreOptions(AccountId, backupDirectory, AllowEmptyReplacement: allowEmptyReplacement, KeepBackup: keepBackup,
                RecordingFolderChange: recordingFolderChange), clock.Now);
        if (cloudCaptureFolder is not null && CaptureFolder() is { } current
            && !WindowsPath.Parse(current).Equals(WindowsPath.Parse(cloudCaptureFolder)))
        {
            if (!result.Changed)
            {
                using var connection = LibraryDatabase.OpenReadOnly(databasePath);
                DatabaseBackup.Create(connection, backupDirectory, AccountId, clock.Now);
            }
            CaptureFolderSetting.Change(databasePath, current, cloudCaptureFolder);
        }
        return result;
    }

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
