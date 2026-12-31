using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using MedalSync.Config;
using MedalSync.Util;

namespace MedalSync.Ascent;

/// <summary>This PC's record of files verified on both sides, by relative path, with their sizes.</summary>
internal sealed record AscentManifest(int Format, string LibraryId, DateTimeOffset? LastSyncedAt, IReadOnlyDictionary<string, long> Files)
{
    public const int CurrentFormat = 1;
    public const string FileName = "ascent-sync-state.json";
}

/// <summary>A reviewed list of removals. Applying it needs exactly the reviewed state.</summary>
internal sealed record AscentRemovalReview(int Format, string LibraryId, DateTimeOffset CreatedAt, string LocalRoot, string Remote,
    IReadOnlyList<AscentEntry> RemovedLocally, IReadOnlyList<AscentEntry> RemovedOnServer)
{
    public const int CurrentFormat = 1;
}

internal sealed record AscentSyncResult(int Uploaded, long UploadedBytes, int Downloaded, long DownloadedBytes, AscentPlan Plan);

/// <summary>
/// Copies Ascent's files between this PC and the server. Copy only: it never deletes or overwrites a clip. Each copy
/// goes to a hidden staging folder on the destination, is read back and compared by SHA-256 with the bytes read from the
/// source, and only then renamed into place, so Ascent and the other PC never see a partial file. Removals are only
/// ever applied from an explicit review, and go to a trash folder rather than being deleted.
/// </summary>
internal sealed class AscentSync
{
    public const string StagingFolder = ".medal-sync-partial";
    public const string TrashFolder = ".medal-sync-trash";
    private const int ChunkBytes = 1 << 20;
    private static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db" };

    private readonly AscentSyncConfig _config;
    private readonly string _manifestPath;
    private readonly Func<DateTime> _utcNow;
    private readonly Action _guard;
    private readonly Action<string> _log;

    public AscentSync(AscentSyncConfig config, LocalState state, Func<DateTime>? utcNow = null, Action? guard = null, Action<string>? log = null)
    {
        _config = config;
        _manifestPath = Path.Combine(state.Root, AscentManifest.FileName);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _guard = guard ?? (() => { });
        _log = log ?? (_ => { });
    }

    /// <summary>Both folders reachable and marked for this library. An unreachable share is a wait, never a removal.</summary>
    public void RequireFolders()
    {
        AscentLibraryMarker.Require(_config.LocalRoot, _config.LibraryId, "The Ascent folder", offlineIsWaiting: false);
        AscentLibraryMarker.Require(_config.Remote, _config.LibraryId, "The server folder", offlineIsWaiting: true);
    }

    /// <summary>
    /// The most recent write anywhere under the local folder, including Ascent's own staging folders, or null when it
    /// is empty. A write within the settle time means Ascent is recording or importing.
    /// </summary>
    public DateTime? LastLocalWrite()
    {
        DateTime? latest = null;
        var top = new DirectoryInfo(_config.LocalRoot);
        foreach (var info in top.EnumerateFiles("*", Recursive))
        {
            // Medal Sync's own downloads and trash are not Ascent activity; Ascent's own staging folders are.
            string first = Path.GetRelativePath(top.FullName, info.FullName).Split(Path.DirectorySeparatorChar)[0];
            if (info.Name == AscentLibraryMarker.FileName || first is StagingFolder or TrashFolder) continue;
            if (latest is null || info.LastWriteTimeUtc > latest) latest = info.LastWriteTimeUtc;
        }
        return latest;
    }

    public bool Quiet() => LastLocalWrite() is not { } last || _utcNow() - last >= _config.Settle;

    public AscentManifest ReadManifest()
    {
        if (!File.Exists(_manifestPath)) return new(AscentManifest.CurrentFormat, _config.LibraryId, null, new Dictionary<string, long>());
        var manifest = Json.ReadFile<AscentManifest>(_manifestPath, "Ascent sync state");
        if (manifest.Format != AscentManifest.CurrentFormat) throw new InvalidDataException($"Ascent sync state format {manifest.Format} is not supported.");
        // Unlike a missing file, a state file without its file list cannot mean "nothing recorded": a removal would go unrecognized.
        if (manifest.Files is null) throw new InvalidDataException($"The Ascent sync state at '{_manifestPath}' has no file list.");
        if (manifest.LibraryId != _config.LibraryId)
            throw new UnsafeOperationException($"The Ascent sync state at '{_manifestPath}' is for library {manifest.LibraryId}, not {_config.LibraryId}. Keep it as evidence and investigate before syncing.");
        return manifest with { Files = new Dictionary<string, long>(manifest.Files, StringComparer.OrdinalIgnoreCase) };
    }

    private void WriteManifest(Dictionary<string, long> files, DateTimeOffset? syncedAt) =>
        AtomicFile.Replace(_manifestPath, Json.Serialize(new AscentManifest(AscentManifest.CurrentFormat, _config.LibraryId, syncedAt,
            new SortedDictionary<string, long>(files, StringComparer.OrdinalIgnoreCase))));

    public AscentPlan Plan()
    {
        RequireFolders();
        var manifest = ReadManifest();
        var local = List(_config.LocalRoot);
        _guard();
        var server = List(_config.Remote);
        return AscentPlanner.Plan(local, server, manifest.Files, Settled);
    }

    /// <summary>Copies every settled new file both ways and records files already on both sides. Never deletes.</summary>
    public AscentSyncResult Run()
    {
        RequireFolders();
        RemoveStaleStaging(_config.LocalRoot);
        RemoveStaleStaging(_config.Remote);
        var plan = Plan();
        var files = new Dictionary<string, long>(ReadManifest().Files, StringComparer.OrdinalIgnoreCase);
        // Files already identical on both sides need no copy; remembering them is what lets a later removal be recognized.
        bool changed = false;
        foreach (var entry in plan.InSync)
            if (!files.TryGetValue(entry.Path, out long size) || size != entry.Size) { files[entry.Path] = entry.Size; changed = true; }
        if (changed) WriteManifest(files, null);
        int uploaded = 0, downloaded = 0;
        long uploadedBytes = 0, downloadedBytes = 0;
        foreach (var file in plan.Uploads)
        {
            _guard();
            if (!Copy(file, _config.LocalRoot, _config.Remote)) continue;
            files[file.Path] = file.Size;
            WriteManifest(files, null);
            uploaded++;
            uploadedBytes += file.Size;
            _log($"ascent: uploaded {file.Path} ({file.Size} bytes, verified)");
        }
        foreach (var file in plan.Downloads)
        {
            _guard();
            if (!Copy(file, _config.Remote, _config.LocalRoot)) continue;
            files[file.Path] = file.Size;
            WriteManifest(files, null);
            downloaded++;
            downloadedBytes += file.Size;
            _log($"ascent: downloaded {file.Path} ({file.Size} bytes, verified)");
        }
        WriteManifest(files, new DateTimeOffset(_utcNow(), TimeSpan.Zero));
        return new(uploaded, uploadedBytes, downloaded, downloadedBytes, plan);
    }

    public AscentRemovalReview ReviewRemovals()
    {
        var plan = Plan();
        return new(AscentRemovalReview.CurrentFormat, _config.LibraryId, new DateTimeOffset(_utcNow(), TimeSpan.Zero),
            _config.LocalRoot, _config.Remote, plan.RemovedLocally, plan.RemovedOnServer);
    }

    /// <summary>
    /// Applies an unchanged review. Accepting moves the remaining copy of each removed clip to that side's trash folder;
    /// <paramref name="restore"/> instead copies it back to the side it is missing from. Changes nothing unless every
    /// reviewed entry still matches.
    /// </summary>
    public (int Files, long Bytes) ApplyRemovals(AscentRemovalReview review, bool restore)
    {
        if (review.Format != AscentRemovalReview.CurrentFormat) throw new InvalidDataException($"Ascent removal review format {review.Format} is not supported.");
        if (review.LibraryId != _config.LibraryId || !SamePath(review.LocalRoot, _config.LocalRoot) || !SamePath(review.Remote, _config.Remote))
            throw new UnsafeOperationException("That review is for another Ascent library or folder; create a new review.");
        var current = ReviewRemovals();
        string[] Changed(IReadOnlyList<AscentEntry> reviewed, IReadOnlyList<AscentEntry> now) =>
            reviewed.Where(r => !now.Any(n => string.Equals(n.Path, r.Path, StringComparison.OrdinalIgnoreCase) && n.Size == r.Size))
                .Select(r => r.Path).ToArray();
        string[] stale = [.. Changed(review.RemovedLocally, current.RemovedLocally), .. Changed(review.RemovedOnServer, current.RemovedOnServer)];
        if (stale.Length > 0)
            throw new UnsafeOperationException($"{stale.Length} reviewed file(s) changed since the review, for example '{stale[0]}'. Nothing was changed; create a new review.");
        var files = new Dictionary<string, long>(ReadManifest().Files, StringComparer.OrdinalIgnoreCase);
        string stamp = _utcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        int count = 0;
        long bytes = 0;
        void Handle(AscentEntry entry, string present, string missing)
        {
            _guard();
            if (restore)
            {
                var source = new FileInfo(Path.Combine(present, entry.Path));
                if (!Copy(new AscentFile(entry.Path, source.Length, source.LastWriteTimeUtc), present, missing, requireSettled: false))
                    throw new IOException($"'{entry.Path}' could not be copied back; it is unchanged where it is.");
                _log($"ascent: restored {entry.Path} to {missing}");
            }
            else
            {
                string target = Path.Combine(present, TrashFolder, stamp, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Path.Combine(present, entry.Path), target, overwrite: false);
                files.Remove(entry.Path);
                _log($"ascent: accepted removal of {entry.Path}; moved the remaining copy to {target}");
            }
            WriteManifest(files, null);
            count++;
            bytes += entry.Size;
        }
        foreach (var entry in review.RemovedLocally) Handle(entry, _config.Remote, _config.LocalRoot);
        foreach (var entry in review.RemovedOnServer) Handle(entry, _config.LocalRoot, _config.Remote);
        return (count, bytes);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Every clip file under <paramref name="root"/>. Anything inside a folder or named with a leading dot is skipped:
    /// that covers the library marker, Medal Sync's staging and trash folders and Ascent's own <c>.importing</c> folder.
    /// </summary>
    internal static List<AscentFile> List(string root)
    {
        var result = new List<AscentFile>();
        var top = new DirectoryInfo(root);
        foreach (var info in top.EnumerateFiles("*", Recursive))
        {
            string relative = Path.GetRelativePath(top.FullName, info.FullName);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')) || SkippedNames.Contains(info.Name)
                || info.Attributes.HasFlag(FileAttributes.System)) continue;
            result.Add(new(relative, info.Length, info.LastWriteTimeUtc));
        }
        return result;
    }

    /// <summary>Unchanged for the settle time and not open for writing by anyone.</summary>
    internal bool Settled(AscentFile file)
    {
        if (_utcNow() - file.ModifiedUtc < _config.Settle) return false;
        try
        {
            using var stream = new FileStream(Path.Combine(_config.LocalRoot, file.Path), FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Staging files older than a day were left by a stopped copy; they were never renamed into place.</summary>
    private void RemoveStaleStaging(string root)
    {
        string staging = Path.Combine(root, StagingFolder);
        if (!Directory.Exists(staging)) return;
        foreach (var info in new DirectoryInfo(staging).EnumerateFiles())
        {
            if (_utcNow() - info.LastWriteTimeUtc < TimeSpan.FromDays(1)) continue;
            try { info.Delete(); }
            catch (IOException) { /* Still open; a later run removes it. */ }
        }
    }

    /// <summary>
    /// Copies one file without ever replacing an existing destination. False when the source changed during the copy
    /// or the destination appeared meanwhile; it is then left for the next run and nothing partial stays visible.
    /// </summary>
    private bool Copy(AscentFile file, string fromRoot, string toRoot, bool requireSettled = true)
    {
        string source = Path.Combine(fromRoot, file.Path);
        string destination = Path.Combine(toRoot, file.Path);
        string stagingDirectory = Path.Combine(toRoot, StagingFolder);
        Directory.CreateDirectory(stagingDirectory);
        string staging = Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var before = new FileInfo(source);
            if (!before.Exists || before.Length != file.Size || (requireSettled && before.LastWriteTimeUtc != file.ModifiedUtc)) return false;
            string sourceHash;
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan))
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
                try
                {
                    int read;
                    while ((read = input.Read(buffer, 0, ChunkBytes)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        output.Write(buffer, 0, read);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
                output.Flush(flushToDisk: true);
                sourceHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            var after = new FileInfo(source);
            if (after.Length != before.Length || after.LastWriteTimeUtc != before.LastWriteTimeUtc) return false;
            // Read the copy back from the destination: an unverified copy is never treated as done.
            if (new FileInfo(staging).Length != file.Size || Hashing.Sha256File(staging) != sourceHash)
                throw new IOException($"The copy of '{file.Path}' did not read back identically at '{toRoot}'.");
            File.SetLastWriteTimeUtc(staging, before.LastWriteTimeUtc);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination)) return false;
            try { File.Move(staging, destination, overwrite: false); }
            catch (IOException) when (File.Exists(destination)) { return false; }
            return true;
        }
        finally
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (IOException) { /* Removed as stale by a later run. */ }
        }
    }
}
