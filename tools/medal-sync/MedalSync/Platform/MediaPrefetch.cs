using MedalSync.Config;
using MedalSync.Coordination;
using MedalSync.Storage;
using MedalSync.Util;

namespace MedalSync.Platform;

/// <param name="Downloaded">Files moved into the persistent local copy by this run.</param>
/// <param name="Remaining">Referenced files still missing locally when the run ended.</param>
/// <param name="Stopped">Why the run ended early, or null when nothing is left to download.</param>
internal sealed record PrefetchResult(long Generation, int Downloaded, long Bytes, int Remaining, long RemainingBytes, string? Stopped);

/// <summary>
/// Downloads clips another PC published into this PC's persistent local copy while it is idle, so the next launch
/// finds them already there. It never takes ownership, writes to the journal or deletes library media: it only reads
/// the newest committed, verified generation; downloads into a staging folder beside the local copy; byte-checks
/// each file against primary storage and the size the generation's asset manifest recorded; then moves it into the
/// local copy, never replacing a file that is already there. Launch still hydrates and verifies as before.
/// </summary>
internal sealed class MediaPrefetch(MedalSyncConfig config, LocalState state, CoordinationStore store, DeviceIdentity device,
    Action requireIdle, Action<IReadOnlyList<string>>? execute = null, Func<string, VolumeInfo?>? volumes = null)
{
    /// <summary>Inside the local root so verified files move into place on the same disk.</summary>
    public const string StagingFolder = ".medal-sync-prefetch";
    internal const int BatchFiles = 20;
    internal const long BatchBytes = 2L << 30;

    /// <summary>Prefetch never uses more than this, even when <c>replication.bandwidthLimitMiB</c> allows foreground copies more.</summary>
    internal const int BackgroundLimitMiB = 2;
    private readonly Func<string, VolumeInfo?> _volumes = volumes ?? StorageVolume.Describe;

    /// <summary>Off unless there is a persistent local copy; then on unless <c>replication.prefetchWhileIdle</c> is false.</summary>
    public static bool Enabled(MedalSyncConfig config) =>
        config.Replication is { LocalCopyRoot: not null } replication && replication.PrefetchWhileIdle != false;

    private string LocalRoot => config.Replication?.LocalCopyRoot ?? throw new UnsafeOperationException("Prefetch needs a persistent local copy (replication.localCopyRoot).");

    public string Staging => WindowsPath.Parse(LocalRoot).Append(StagingFolder).Display;

    /// <summary>What a run would download now, newest first, without downloading anything.</summary>
    public (long Generation, IReadOnlyList<(string Relative, long Size)> Files) Plan()
    {
        using var download = new MediaDownload(config, state, StagingFolder);
        return Plan(download);
    }

    private (long Generation, IReadOnlyList<(string Relative, long Size)> Files) Plan(MediaDownload download)
    {
        requireIdle();
        var journal = RequireNotOwned();
        // Read verifies the generation's files against its manifest; a generation that fails is never prefetched from.
        var generation = store.Generations.Read(journal.CommittedGeneration);
        download.RequireLocal();
        var recorded = generation.Assets.Present
            .Select(a => (Entry: a, Ok: WindowsPath.TryParse(a.Path, out var path, out _) && path.IsWithin(config.Capture), Path: path))
            .Where(a => a.Ok)
            .GroupBy(a => string.Join('/', a.Path!.Segments.Skip(config.Capture.Segments.Count)), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Entry, StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Relative, long Size, DateTimeOffset At)>();
        foreach (var (relative, _) in ReplicationPlan.Media(generation.Snapshot, config.Capture))
        {
            // Only files the generation recorded as present on primary storage, with the size it recorded.
            if (!recorded.TryGetValue(relative, out var entry) || download.Present(relative)) continue;
            files.Add((relative, entry.Length, new DateTimeOffset(DateTime.SpecifyKind(entry.LastWriteUtc, DateTimeKind.Utc))));
        }
        return (journal.CommittedGeneration, files.OrderByDescending(f => f.At).ThenBy(f => f.Relative, StringComparer.Ordinal)
            .Select(f => (f.Relative, f.Size)).ToArray());
    }

    public PrefetchResult Run()
    {
        using var download = new MediaDownload(config, state, StagingFolder);
        var (generation, files) = Plan(download);
        download.Recover();
        var primary = PrimaryStorage.Checker(config, state, requireIdle);
        var replication = new StorageReplication(config, state, requireIdle, execute, primary: primary, idle: true);
        int downloaded = 0;
        long bytes = 0;
        int next = 0;
        string? stopped = null;
        try
        {
            while (next < files.Count)
            {
                var batch = Batch(files, next);
                if (!HasRoom(batch.Sum(f => f.Size))) { stopped = "space"; break; }
                requireIdle();
                RequireSameGeneration(generation);
                primary.RequireServer();
                replication.Download(download, batch.Select(f => f.Relative).ToArray());
                requireIdle();
                RequireSameGeneration(generation);
                foreach (var (relative, size) in batch)
                {
                    if (!download.Place(relative, size)) continue;
                    downloaded++;
                    bytes += size;
                }
                next += batch.Count;
            }
        }
        catch (OperationCanceledException ex)
        {
            stopped = ex.Message;
        }
        var left = files.Where(f => !download.Present(f.Relative)).ToArray();
        return new(generation, downloaded, bytes, left.Length, left.Sum(f => f.Size), left.Length == 0 ? null : stopped ?? "incomplete");
    }

    private static IReadOnlyList<(string Relative, long Size)> Batch(IReadOnlyList<(string Relative, long Size)> files, int start)
    {
        var batch = new List<(string, long)>();
        long total = 0;
        for (int i = start; i < files.Count && batch.Count < BatchFiles; i++)
        {
            if (batch.Count > 0 && total + files[i].Size > BatchBytes) break;
            batch.Add(files[i]);
            total += files[i].Size;
        }
        return batch;
    }

    private OwnershipRecord RequireNotOwned()
    {
        var journal = store.ReadJournal();
        if (journal.Owner?.DeviceId == device.DeviceId)
            throw new UnsafeOperationException("This PC holds the library; its session downloads what it needs. Nothing was prefetched.");
        if (journal.State != OwnershipState.Clean && journal.Owner is null)
            throw new UnsafeOperationException("The ownership journal is not in a state prefetch understands; nothing was downloaded.");
        return journal;
    }

    private void RequireSameGeneration(long generation)
    {
        var journal = RequireNotOwned();
        if (journal.CommittedGeneration != generation)
            throw new OperationCanceledException("A newer library generation was published; prefetch starts again from it next time.");
    }

    private bool HasRoom(long bytes)
    {
        var volume = StorageVolume.RequirePresent(LocalRoot, "persistent clip storage", _volumes);
        long reserve = (long)config.Mount.MinFreeGiB << 30;
        return bytes <= volume.FreeBytes - reserve;
    }
}
