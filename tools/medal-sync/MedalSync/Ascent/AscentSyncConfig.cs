using MedalSync.Config;
using MedalSync.Util;

namespace MedalSync.Ascent;

/// <summary>
/// Ascent mode: Ascent (ascent.gg) records into <see cref="LocalRoot"/> on each PC and keeps its clip records in the
/// signed-in Ascent account, so only the video files have to travel between PCs. Medal Sync copies them to and from
/// <see cref="Remote"/>. Kept in its own file, <c>ascent.json</c>, so Medal's configuration and the verification receipts
/// bound to it are unchanged.
/// </summary>
internal sealed record AscentSyncConfig(int Format, string LibraryId, string LocalRoot, string Remote)
{
    public const int CurrentFormat = 1;
    public const string FileName = "ascent.json";
    public const int DefaultSettleSeconds = 120;

    /// <summary>
    /// Seconds a file must be left unchanged before it is copied. Ascent writes a recording for as long as a match or a
    /// session lasts; a file changed this recently is still being written. Absent means <see cref="DefaultSettleSeconds"/>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SettleSeconds { get; init; }

    /// <summary>
    /// When true, Ascent replaces Medal on this PC: signing in to Windows starts the Medal Sync status app and Ascent
    /// (<see cref="AscentApp"/>), not Medal. The Medal Library shortcut still opens Medal through Medal Sync when asked.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReplacesMedal { get; init; }

    /// <summary>Computed from <see cref="SettleSeconds"/>; never saved, so the file holds only what the user set.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TimeSpan Settle => TimeSpan.FromSeconds(SettleSeconds ?? DefaultSettleSeconds);

    public static string PathIn(LocalState state) => Path.Combine(state.Root, FileName);

    /// <summary>The configuration, or null when Ascent mode is not set up on this PC.</summary>
    public static AscentSyncConfig? TryLoad(LocalState state)
    {
        string path = PathIn(state);
        return File.Exists(path) ? Load(path) : null;
    }

    public static AscentSyncConfig Load(string path)
    {
        var config = Json.ReadFile<AscentSyncConfig>(path, "Ascent sync configuration");
        config.Validate();
        return config;
    }

    public void Validate()
    {
        var problems = new List<string>();
        if (Format != CurrentFormat) problems.Add($"format {Format} is not supported");
        if (!Coordination.CoordinationStore.IsValidId(LibraryId)) problems.Add("libraryId must be 32 lowercase hex characters");
        if (!IsAbsoluteFolder(LocalRoot)) problems.Add("localRoot must be an absolute folder path such as D:\\Ascent");
        if (!IsAbsoluteFolder(Remote)) problems.Add("remote must be an absolute folder path or a \\\\SERVER\\share folder");
        if (problems.Count == 0 && Overlaps(LocalRoot, Remote)) problems.Add("localRoot and remote must be separate folders, neither inside the other");
        if (SettleSeconds is { } settle && settle is < 30 or > 3600) problems.Add("settleSeconds must be between 30 and 3600");
        if (problems.Count > 0) throw new UnsafeOperationException("Ascent sync configuration: " + string.Join("; ", problems) + ".");
    }

    internal static bool IsAbsoluteFolder(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0
        && !path.Contains("..", StringComparison.Ordinal) && path.TrimEnd('\\', '/').Length > 3;

    internal static bool Overlaps(string a, string b)
    {
        string x = Normalize(a), y = Normalize(b);
        return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd('\\', '/') + "\\";
}

/// <summary>
/// Marker files that prove both folders belong to the same Ascent library. Without them an unreachable share or an
/// unplugged drive would look like every clip had been deleted.
/// </summary>
internal static class AscentLibraryMarker
{
    public const string FileName = ".medal-sync-ascent";

    public static string PathIn(string root) => Path.Combine(root, FileName);

    /// <summary>The library ID in <paramref name="root"/>'s marker, or null when there is none.</summary>
    public static string? Read(string root)
    {
        string path = PathIn(root);
        if (!File.Exists(path)) return null;
        string id = File.ReadAllText(path).Trim();
        return Coordination.CoordinationStore.IsValidId(id) ? id
            : throw new InvalidDataException($"'{path}' is not an Ascent library marker.");
    }

    public static void Write(string root, string libraryId)
    {
        Directory.CreateDirectory(root);
        AtomicFile.CreateNew(PathIn(root), System.Text.Encoding.ASCII.GetBytes(libraryId + "\n"));
        File.SetAttributes(PathIn(root), File.GetAttributes(PathIn(root)) | FileAttributes.Hidden);
    }

    /// <summary>Throws unless <paramref name="root"/> is reachable and marked for <paramref name="libraryId"/>.</summary>
    public static void Require(string root, string libraryId, string what, bool offlineIsWaiting)
    {
        if (!Directory.Exists(root))
        {
            string message = $"{what} '{root}' is not reachable.";
            if (offlineIsWaiting) throw new StorageOfflineException(message);
            throw new UnsafeOperationException(message);
        }
        string? found = Read(root);
        if (found is null) throw new UnsafeOperationException($"{what} '{root}' has no Ascent library marker. Run 'medal-sync ascent init' for it first.");
        if (found != libraryId) throw new UnsafeOperationException($"{what} '{root}' belongs to another Ascent library ({found}).");
    }
}
