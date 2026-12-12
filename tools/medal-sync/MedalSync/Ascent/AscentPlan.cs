namespace MedalSync.Ascent;

/// <summary>One file under a library root: its path relative to the root (backslashes), size and last write time.</summary>
internal sealed record AscentFile(string Path, long Size, DateTime ModifiedUtc);

/// <summary>A file present on one side, as listed in a removal review.</summary>
internal sealed record AscentEntry(string Path, long Size);

/// <summary>
/// What a sync would do. Only <see cref="Uploads"/> and <see cref="Downloads"/> are ever applied automatically; every
/// other group waits for the user, because copying it back could resurrect a deliberate deletion and deleting it could
/// lose a clip.
/// </summary>
internal sealed record AscentPlan(
    IReadOnlyList<AscentFile> Uploads,
    IReadOnlyList<AscentFile> Downloads,
    IReadOnlyList<AscentFile> Unsettled,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<AscentEntry> RemovedLocally,
    IReadOnlyList<AscentEntry> RemovedOnServer,
    IReadOnlyList<AscentEntry> InSync)
{
    public long UploadBytes => Uploads.Sum(f => f.Size);
    public long DownloadBytes => Downloads.Sum(f => f.Size);
    public bool HasRemovals => RemovedLocally.Count + RemovedOnServer.Count > 0;

    public string Summary() =>
        $"{Uploads.Count} to upload ({Storage.StorageVolume.Gb(UploadBytes)}), {Downloads.Count} to download ({Storage.StorageVolume.Gb(DownloadBytes)}), "
        + $"{InSync.Count} already on both, {Unsettled.Count} still being written, {Conflicts.Count} conflict(s), "
        + $"{RemovedLocally.Count} removed on this PC and {RemovedOnServer.Count} removed from the server awaiting review.";
}

internal static class AscentPlanner
{
    /// <summary>
    /// Classifies every path. <paramref name="synced"/> is this PC's record of files known to be on both sides after
    /// an earlier verified copy, with their sizes: a file missing from one side that is in the record was removed
    /// there; one that is not in the record is new on the other side.
    /// </summary>
    public static AscentPlan Plan(IReadOnlyCollection<AscentFile> local, IReadOnlyCollection<AscentFile> server,
        IReadOnlyDictionary<string, long> synced, Func<AscentFile, bool> settled)
    {
        var localByPath = local.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var serverByPath = server.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        List<AscentFile> uploads = [], downloads = [], unsettled = [];
        List<string> conflicts = [];
        List<AscentEntry> removedLocally = [], removedOnServer = [], inSync = [];
        foreach (var file in local.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (serverByPath.TryGetValue(file.Path, out var remote))
            {
                if (remote.Size == file.Size) inSync.Add(new(file.Path, file.Size));
                else conflicts.Add(file.Path);
            }
            else if (synced.ContainsKey(file.Path)) removedOnServer.Add(new(file.Path, file.Size));
            else if (settled(file)) uploads.Add(file);
            else unsettled.Add(file);
        }
        foreach (var file in server.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (localByPath.ContainsKey(file.Path)) continue;
            if (synced.ContainsKey(file.Path)) removedLocally.Add(new(file.Path, file.Size));
            else downloads.Add(file);
        }
        return new(uploads, downloads, unsettled, conflicts, removedLocally, removedOnServer, inSync);
    }
}
