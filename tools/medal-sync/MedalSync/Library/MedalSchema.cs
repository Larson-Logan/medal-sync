using System.Text;
using System.Text.RegularExpressions;
using MedalSync.Util;
using Microsoft.Data.Sqlite;

namespace MedalSync.Library;

/// <summary>What a library database's schema looks like, as read from it.</summary>
internal sealed record SchemaInfo(
    long UserVersion,
    string Fingerprint,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Columns,
    long? DefinitionsVersion)
{
    public bool IsSupported =>
        MedalSchema.IsSupported(UserVersion, Fingerprint)
        && DefinitionsVersion == MedalSchema.ExpectedDefinitionsVersion(UserVersion);
}

/// <summary>
/// The Medal library schema this build understands. Anything else is refused:
/// a future Medal schema needs a reviewed adapter, never a silent coercion.
/// </summary>
internal static partial class MedalSchema
{
    private const string Version4Fingerprint = "5d696e3f51fe0b52494cd0c50b011540f7f2db117295ba11b9226579fdea6420";
    private const string Version5Fingerprint = "a3c0354bf126b9c33ce485b1ecaf575b786096afbe0190fd40ec799471accac4";
    private const string Version6Fingerprint = "d04ef26ffe6d8318b287ec29bdb64d0eeb2a1fda4e67562f9f337fe6e88e2127";
    public const string StoryboardPath = "storyboard_path";

    /// <summary><c>content_counts.__defsVersion</c>: the counter trigger definitions.</summary>
    public static long ExpectedDefinitionsVersion(long schemaVersion) => schemaVersion == 6 ? 4 : 3;

    /// <summary>
    /// Normalized schema fingerprints from Medal 2643.583.1, 2649.702.1 and 2650.738.1.
    /// </summary>
    public static IReadOnlyList<string> SupportedFingerprints { get; } = [Version4Fingerprint, Version5Fingerprint, Version6Fingerprint];

    public static bool IsSupported(long version, string fingerprint) => Rank(version, fingerprint) >= 0;

    /// <summary>
    /// A reviewed Medal migration and the nullable <c>contents</c> columns it appends.
    /// Schema 6 adds local indexes and derived tag tables, with the shared columns intact.
    /// </summary>
    private sealed record AddedColumns(long Version, string Fingerprint, IReadOnlyList<string> Columns);

    /// <summary>Supported schemas, oldest first. Each entry after the first lists the columns it appends.</summary>
    private static readonly IReadOnlyList<AddedColumns> Schemas =
    [
        new(4, Version4Fingerprint, []),
        new(5, Version5Fingerprint, [StoryboardPath]),
        new(6, Version6Fingerprint, []),
    ];

    private static int Rank(long version, string fingerprint)
    {
        for (int i = 0; i < Schemas.Count; i++)
        {
            if (Schemas[i].Version == version && Schemas[i].Fingerprint == fingerprint) return i;
        }
        return -1;
    }

    /// <summary>
    /// Fits a snapshot to another supported schema, for a local database that has that schema.
    /// Upgrading appends Medal's new columns as null, as Medal's own migration does. Downgrading
    /// drops them; the shared generation keeps their values and <see cref="Lift"/> puts them back
    /// when this PC publishes. Anything unsupported is returned unchanged for the caller to refuse.
    /// </summary>
    public static LibrarySnapshot ConvertSnapshot(LibrarySnapshot snapshot, long targetVersion, string targetFingerprint)
    {
        int from = Rank(snapshot.SchemaVersion, snapshot.SchemaFingerprint);
        int to = Rank(targetVersion, targetFingerprint);
        if (from < 0 || to < 0 || from == to) return snapshot;

        var contents = snapshot.Table("contents");
        TableSnapshot converted;
        var added = Schemas.Skip(Math.Min(from, to) + 1).Take(Math.Abs(to - from)).SelectMany(s => s.Columns).ToArray();
        if (added.Length == 0)
        {
            converted = contents;
        }
        else if (to > from)
        {
            converted = contents with
            {
                Columns = [.. contents.Columns, .. added],
                Rows = contents.Rows.Select(row => (IReadOnlyList<Cell?>)[.. row, .. new Cell?[added.Length]]).ToArray(),
            };
        }
        else
        {
            converted = contents with
            {
                Columns = contents.Columns.SkipLast(added.Length).ToArray(),
                Rows = contents.Rows.Select(row => (IReadOnlyList<Cell?>)row.SkipLast(added.Length).ToArray()).ToArray(),
            };
        }
        return LibrarySnapshot.Create(snapshot.AccountId, targetVersion, targetFingerprint,
            [converted, snapshot.Table("deleted_contents"), ConvertCounterDefinitions(snapshot, targetVersion)]);
    }

    public static bool HasExpectedCounterDefinitions(LibrarySnapshot snapshot, long schemaVersion)
    {
        var counts = snapshot.Table("content_counts");
        int key = counts.ColumnIndex("key");
        int count = counts.ColumnIndex("count");
        var definitions = counts.Rows.SingleOrDefault(row => TableSnapshot.Text(row[key]) == DefinitionsVersionKey);
        return definitions?[count] is IntegerCell number && number.Value == ExpectedDefinitionsVersion(schemaVersion);
    }

    private static TableSnapshot ConvertCounterDefinitions(LibrarySnapshot snapshot, long targetVersion)
    {
        var counts = snapshot.Table("content_counts");
        long target = ExpectedDefinitionsVersion(targetVersion);
        if (ExpectedDefinitionsVersion(snapshot.SchemaVersion) == target) return counts;
        if (!HasExpectedCounterDefinitions(snapshot, snapshot.SchemaVersion))
            throw new IncompatibleLibraryException("The snapshot's counter definitions version is missing or unsupported.");

        // Schema 6 keeps the existing counters and adds separate local tag indexes.
        int key = counts.ColumnIndex("key");
        int count = counts.ColumnIndex("count");
        var rows = counts.Rows.Select(row =>
        {
            if (TableSnapshot.Text(row[key]) != DefinitionsVersionKey) return row;
            var updated = row.ToArray();
            updated[count] = IntegerCell.Of(target);
            return updated;
        }).ToArray();
        return counts with { Rows = rows };
    }

    /// <summary>
    /// Whether <see cref="Lift"/> against a basis of that schema could change <paramref name="local"/>:
    /// the basis is newer, or an appended column has empty cells. Lets callers skip loading a
    /// generation's rows when only its manifest is needed.
    /// </summary>
    public static bool CanLift(LibrarySnapshot local, long basisVersion, string basisFingerprint)
    {
        int localRank = Rank(local.SchemaVersion, local.SchemaFingerprint);
        int basisRank = Rank(basisVersion, basisFingerprint);
        if (localRank < 0 || basisRank < 0) return false;
        if (local.SchemaVersion == 6 && basisVersion == 5) return true;
        if (localRank > basisRank) return false;
        if (localRank < basisRank) return true;
        var contents = local.Table("contents");
        return Schemas.Skip(1).Take(localRank).SelectMany(s => s.Columns)
            .Any(column => contents.Rows.Any(row => row[contents.ColumnIndex(column)] is null));
    }

    /// <summary>
    /// The local library as the shared library of <paramref name="basis"/> holds it. Medal updates
    /// reach PCs on different days, so a PC can be a schema behind the generation it started from.
    /// It cannot store the columns a later Medal appended, so each row it kept carries the values
    /// <paramref name="basis"/> had for that clip (by <c>local_content_id</c>).
    /// <para>
    /// Medal can also update and migrate during such a session: the column then exists locally,
    /// empty for every clip that was restored without it, while the new Medal may fill it for new
    /// clips. A column counts as dropped on this PC when none of the values <paramref name="basis"/>
    /// has for it survive locally; only its empty cells are then filled from the basis. A PC that
    /// restored the column keeps at least one of those values, so nothing is resurrected for it.
    /// That inference is only the fallback: <paramref name="dropped"/> names the columns this PC's
    /// last restore is known to have dropped (<see cref="DroppedColumns"/>). Those stay carried even
    /// after a checkpoint whose values the new Medal has started to reproduce.
    /// </para>
    /// Nothing is lost when a lagging PC publishes, and an unchanged library lifts to exactly
    /// <paramref name="basis"/>. Schema 6 can also publish in schema 5 because it
    /// adds only local, derived data. Other newer schemas publish as themselves.
    /// </summary>
    /// <summary>The columns <see cref="ConvertSnapshot"/> drops when it fits <paramref name="snapshot"/> to an older schema.</summary>
    public static IReadOnlyList<string> DroppedColumns(LibrarySnapshot snapshot, long targetVersion, string targetFingerprint)
    {
        int from = Rank(snapshot.SchemaVersion, snapshot.SchemaFingerprint);
        int to = Rank(targetVersion, targetFingerprint);
        return from < 0 || to < 0 || to >= from ? [] : Schemas.Skip(to + 1).Take(from - to).SelectMany(s => s.Columns).ToArray();
    }

    public static LibrarySnapshot Lift(LibrarySnapshot local, LibrarySnapshot basis, IReadOnlyCollection<string>? dropped = null)
    {
        int localRank = Rank(local.SchemaVersion, local.SchemaFingerprint);
        int basisRank = Rank(basis.SchemaVersion, basis.SchemaFingerprint);
        if (localRank < 0 || basisRank < 0 || local.AccountId != basis.AccountId) return local;
        if (local.SchemaVersion == 6 && basis.SchemaVersion < 6)
        {
            // Keep existing libraries readable by older Medal Sync builds. Schema 5
            // stores every shared field, including storyboards added after schema 4.
            local = ConvertSnapshot(local, 5, Version5Fingerprint);
            localRank = Rank(local.SchemaVersion, local.SchemaFingerprint);
        }
        if (localRank > basisRank) return local;

        var lifted = ConvertSnapshot(local, basis.SchemaVersion, basis.SchemaFingerprint);
        var contents = lifted.Table("contents");
        var source = basis.Table("contents");
        string key = NaturalKey("contents");
        int id = contents.ColumnIndex(key);
        int sourceId = source.ColumnIndex(key);
        var previous = source.Rows
            .Where(row => TableSnapshot.Text(row[sourceId]) is not null)
            .ToDictionary(row => TableSnapshot.Text(row[sourceId])!, StringComparer.Ordinal);
        IReadOnlyList<Cell?>? Before(IReadOnlyList<Cell?> row) =>
            TableSnapshot.Text(row[id]) is { } clip && previous.TryGetValue(clip, out var before) ? before : null;

        var carried = Schemas.Skip(1).Take(basisRank).SelectMany(s => s.Columns)
            .Select(column => (Index: contents.ColumnIndex(column), Source: source.ColumnIndex(column)))
            .Where(c => source.Rows.Any(row => row[c.Source] is not null)
                && (dropped?.Contains(contents.Columns[c.Index]) == true
                    || !contents.Rows.Any(row => row[c.Index] is not null && Equals(row[c.Index], Before(row)?[c.Source]))))
            .ToArray();
        if (carried.Length == 0) return lifted;

        var rows = contents.Rows.Select(row =>
        {
            if (Before(row) is not { } before || carried.All(c => row[c.Index] is not null)) return row;
            var copy = row.ToArray();
            foreach (var (index, from) in carried) copy[index] ??= before[from];
            return (IReadOnlyList<Cell?>)copy;
        }).ToArray();
        return LibrarySnapshot.Create(lifted.AccountId, lifted.SchemaVersion, lifted.SchemaFingerprint,
            [contents with { Rows = rows }, lifted.Table("deleted_contents"), lifted.Table("content_counts")]);
    }

    /// <summary>Proves an upgraded local library still matches schema 4 history when all storyboards are null.</summary>
    public static string? PreviousSnapshotDigest(LibrarySnapshot snapshot)
    {
        if ((snapshot.SchemaVersion, snapshot.SchemaFingerprint) is (6, Version6Fingerprint))
            snapshot = ConvertSnapshot(snapshot, 5, Version5Fingerprint);
        if ((snapshot.SchemaVersion, snapshot.SchemaFingerprint) is not (5, Version5Fingerprint)) return null;
        var contents = snapshot.Table("contents");
        if (contents.Columns[^1] != StoryboardPath || contents.Rows.Any(row => row[^1] is not null)) return null;

        var previous = contents with
        {
            Columns = contents.Columns.SkipLast(1).ToArray(),
            Rows = contents.Rows.Select(row => (IReadOnlyList<Cell?>)row.SkipLast(1).ToArray()).ToArray(),
        };
        return LibrarySnapshot.Create(snapshot.AccountId, 4, Version4Fingerprint,
            [previous, snapshot.Table("deleted_contents"), snapshot.Table("content_counts")]).Digest();
    }

    /// <summary>Tables that make up the shared library, in canonical order.</summary>
    public static readonly IReadOnlyList<string> LibraryTables = ["contents", "deleted_contents", "content_counts"];

    /// <summary>Machine-specific settings, account state and hardware IDs. Never transferred.</summary>
    public const string DeviceTable = "key_values";

    public const string DefinitionsVersionKey = "__defsVersion";

    /// <summary>The JSONB column of a library table, if it has one.</summary>
    public static string? JsonColumn(string table) => table switch
    {
        "contents" => "metadata",
        "deleted_contents" => "blob",
        _ => null,
    };

    /// <summary>The unique, non-null column that identifies a row.</summary>
    public static string NaturalKey(string table) => table switch
    {
        "contents" => "local_content_id",
        "deleted_contents" => "local_content_id",
        "content_counts" => "key",
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Not a library table."),
    };

    public static SchemaInfo Read(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        long userVersion = Scalar<long>(connection, transaction, "PRAGMA user_version");
        var entries = new List<(string Type, string Name, string Table, string Sql)>();
        using (var command = Command(connection, transaction,
            "SELECT type, name, tbl_name, sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%'"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                entries.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
        }
        var columns = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (string table in LibraryTables.Append(DeviceTable))
        {
            var names = new List<string>();
            using var command = Command(connection, transaction, $"SELECT name FROM pragma_table_info({Literal(table)})");
            using var reader = command.ExecuteReader();
            while (reader.Read()) names.Add(reader.GetString(0));
            columns[table] = names;
        }
        long? definitions = null;
        if (columns["content_counts"].Contains("key") && columns["content_counts"].Contains("count"))
        {
            using var command = Command(connection, transaction,
                "SELECT count FROM content_counts WHERE key = $key");
            command.Parameters.AddWithValue("$key", DefinitionsVersionKey);
            object? value = command.ExecuteScalar();
            definitions = value is long number ? number : null;
        }
        return new SchemaInfo(userVersion, ComputeFingerprint(userVersion, entries), columns, definitions);
    }

    public static void RequireSupported(SchemaInfo schema, string where)
    {
        if (schema.IsSupported) return;
        throw new IncompatibleLibraryException(
            $"The Medal library at {where} uses an unsupported schema (user_version {schema.UserVersion}, "
            + $"definitions {schema.DefinitionsVersion?.ToString() ?? "missing"}, fingerprint {schema.Fingerprint}). "
            + "Medal has probably been updated. Nothing was changed; update and retest the medal-sync schema adapter first.");
    }

    /// <summary>
    /// Fingerprint: SHA-256 of the user version and every schema object, sorted
    /// by type then name, with whitespace runs collapsed. Indexes are included
    /// so any schema change at all is noticed.
    /// </summary>
    internal static string ComputeFingerprint(long userVersion, IEnumerable<(string Type, string Name, string Table, string Sql)> entries)
    {
        var text = new StringBuilder();
        text.Append(userVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var entry in entries
            .OrderBy(e => e.Type, StringComparer.Ordinal)
            .ThenBy(e => e.Name, StringComparer.Ordinal))
        {
            text.Append('\n').Append(entry.Type).Append('\t').Append(entry.Name).Append('\t')
                .Append(entry.Table).Append('\t').Append(Whitespace().Replace(entry.Sql, " ").Trim());
        }
        return Hashing.Sha256Hex(Encoding.UTF8.GetBytes(text.ToString()));
    }

    internal static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string Literal(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    internal static T Scalar<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = Command(connection, transaction, sql);
        object? value = command.ExecuteScalar();
        return value is T typed ? typed : throw new InvalidDataException($"'{sql}' returned {value ?? "null"}.");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
