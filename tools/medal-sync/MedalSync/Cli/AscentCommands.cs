using MedalSync.Ascent;
using MedalSync.Config;
using MedalSync.Util;

namespace MedalSync.Cli;

/// <summary>
/// <c>ascent init|status|sync|removals</c>: Ascent mode. Exit 0 done, 1 refused, 3 waiting (Ascent is writing, the
/// server is offline or another Ascent sync is running).
/// </summary>
internal static class AscentCommands
{
    internal const string MutexName = @"Local\MedalSync.AscentSync";

    public static int Init(Arguments args, TextWriter output, LocalState? state = null)
    {
        state ??= LocalState.ForCurrentUser();
        string localRoot = args.Required("--local-root");
        string remote = args.Required("--remote");
        bool replacesMedal = args.Flag("--replaces-medal");
        bool apply = args.Flag("--apply");
        args.RequireAllUsed();
        string path = AscentSyncConfig.PathIn(state);
        if (File.Exists(path)) throw new UnsafeOperationException($"Ascent mode is already set up on this PC: '{path}' exists. Keep it; init never replaces it.");
        // Validate the shape before touching either folder.
        new AscentSyncConfig(AscentSyncConfig.CurrentFormat, new string('0', 32), localRoot, remote).Validate();
        if (!Directory.Exists(remote))
            throw new StorageOfflineException($"The server folder '{remote}' is not reachable. Create it on the share (or reconnect it) first.");
        string? serverId = AscentLibraryMarker.Read(remote);
        string? localId = Directory.Exists(localRoot) ? AscentLibraryMarker.Read(localRoot) : null;
        if (serverId is not null && localId is not null && serverId != localId)
            throw new UnsafeOperationException($"'{localRoot}' belongs to Ascent library {localId} but '{remote}' to {serverId}. Choose matching folders.");
        string id = serverId ?? localId ?? Guid.NewGuid().ToString("N");
        var config = new AscentSyncConfig(AscentSyncConfig.CurrentFormat, id, localRoot, remote) { ReplacesMedal = replacesMedal };
        config.Validate();
        output.WriteLine(serverId is null && localId is null
            ? $"New Ascent library {id}: Ascent folder {localRoot}, server folder {remote}."
            : $"Joining Ascent library {id}: Ascent folder {localRoot}, server folder {remote}.");
        output.WriteLine(replacesMedal
            ? "Ascent replaces Medal here: signing in to Windows will start Medal Sync's status app but not Medal."
            : "Medal still starts at sign-in as before (add --replaces-medal to stop that).");
        if (!apply)
        {
            output.WriteLine("Preview only: repeat with --apply to write the markers and ascent.json. No clip is copied until 'ascent sync --apply'.");
            return 0;
        }
        if (serverId is null) AscentLibraryMarker.Write(remote, id);
        if (localId is null) AscentLibraryMarker.Write(localRoot, id);
        AtomicFile.CreateNew(path, Json.Serialize(config));
        output.WriteLine($"Saved {path}. Next: 'medal-sync ascent sync' to preview the first copy.");
        return 0;
    }

    public static int Status(Arguments args, TextWriter output, LocalState? state = null)
    {
        state ??= LocalState.ForCurrentUser();
        args.RequireAllUsed();
        var config = Require(state);
        var sync = new AscentSync(config, state);
        var manifest = sync.ReadManifest();
        output.WriteLine($"Ascent library {config.LibraryId}: {config.LocalRoot} <-> {config.Remote}.");
        output.WriteLine(manifest.LastSyncedAt is { } at ? $"Last completed sync: {at:u}." : "No sync has completed on this PC yet.");
        try
        {
            var plan = sync.Plan();
            output.WriteLine(plan.Summary());
            Explain(plan, output);
            return 0;
        }
        catch (StorageOfflineException ex)
        {
            output.WriteLine($"Waiting for the server: {ex.Message}");
            return 3;
        }
    }

    public static int Sync(Arguments args, TextWriter output, LocalState? state = null, Func<DateTime>? utcNow = null)
    {
        state ??= LocalState.ForCurrentUser();
        bool apply = args.Flag("--apply");
        bool whenQuiet = args.Flag("--when-quiet");
        args.RequireAllUsed();
        var config = Require(state);
        var log = new RotatingLog(state.LogDirectory, "ascent-sync");
        using var exclusive = new Mutex(false, MutexName);
        bool acquired;
        try { acquired = exclusive.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            output.WriteLine("Another Ascent sync is running; try again when it finishes.");
            return 3;
        }
        try
        {
            AscentSync? quietCheck = null;
            // In the background, stop between files as soon as Ascent starts writing: reading clips from the same disk
            // while it records could cost the recording frames.
            Action guard = () =>
            {
                if (whenQuiet && quietCheck?.Quiet() == false)
                    throw new OperationCanceledException("Ascent started writing; the rest waits until it is quiet again. Every file copied so far is verified and kept.");
            };
            var sync = new AscentSync(config, state, utcNow, guard, log.Write);
            quietCheck = sync;
            if (whenQuiet)
            {
                sync.RequireFolders();
                if (!sync.Quiet())
                {
                    output.WriteLine($"Ascent is writing to {config.LocalRoot} (recording or importing); sync waits until it has been quiet for {config.Settle.TotalSeconds:0} seconds.");
                    return 3;
                }
            }
            if (!apply)
            {
                var plan = sync.Plan();
                output.WriteLine(plan.Summary());
                Explain(plan, output);
                output.WriteLine("Preview only: add --apply to copy. Nothing is ever deleted or overwritten by sync.");
                return 0;
            }
            log.Write("ascent: sync started");
            var result = sync.Run();
            string done = $"Uploaded {result.Uploaded} file(s) ({Storage.StorageVolume.Gb(result.UploadedBytes)}) and downloaded {result.Downloaded} "
                + $"({Storage.StorageVolume.Gb(result.DownloadedBytes)}), each read back and verified.";
            output.WriteLine(done);
            log.Write("ascent: " + done + " Plan: " + result.Plan.Summary());
            Explain(result.Plan, output);
            int skipped = result.Plan.Uploads.Count + result.Plan.Downloads.Count - result.Uploaded - result.Downloaded;
            if (skipped > 0) output.WriteLine($"{skipped} file(s) changed during the copy and wait for the next sync.");
            return 0;
        }
        catch (StorageOfflineException ex)
        {
            output.WriteLine($"Waiting for the server: {ex.Message} Nothing partial was kept.");
            log.Write("ascent: waiting for the server: " + ex.Message);
            return 3;
        }
        catch (OperationCanceledException ex)
        {
            output.WriteLine(ex.Message);
            log.Write("ascent: " + ex.Message);
            return 3;
        }
        finally { exclusive.ReleaseMutex(); }
    }

    public static int Removals(Arguments args, TextWriter output, LocalState? state = null, Func<DateTime>? utcNow = null)
    {
        state ??= LocalState.ForCurrentUser();
        string? outFile = args.Value("--out");
        string? inFile = args.Value("--in");
        bool apply = args.Flag("--apply");
        bool restore = args.Flag("--restore");
        args.RequireAllUsed();
        if ((outFile is null) == (inFile is null)) throw new UsageException("Give either --out FILE to review removals or --in FILE --apply to apply a review.");
        if (outFile is not null && (apply || restore)) throw new UsageException("--out only writes a review; apply it with --in FILE --apply.");
        if (inFile is not null && !apply) throw new UsageException("--in needs --apply.");
        var config = Require(state);
        var log = new RotatingLog(state.LogDirectory, "ascent-sync");
        using var exclusive = new Mutex(false, MutexName);
        bool acquired;
        try { acquired = exclusive.WaitOne(TimeSpan.FromSeconds(30)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            output.WriteLine("An Ascent sync is running; try again when it finishes.");
            return 3;
        }
        try
        {
            var sync = new AscentSync(config, state, utcNow, log: log.Write);
            if (outFile is not null)
            {
                if (File.Exists(outFile)) throw new UsageException($"{outFile} already exists; choose a new file for the review.");
                var review = sync.ReviewRemovals();
                AtomicFile.CreateNew(outFile, Json.Serialize(review));
                output.WriteLine($"{review.RemovedLocally.Count} clip file(s) removed on this PC are still on the server, and "
                    + $"{review.RemovedOnServer.Count} removed from the server are still on this PC. Review written to {outFile}.");
                foreach (var entry in review.RemovedLocally) output.WriteLine($"  removed here, on server: {entry.Path} ({entry.Size} bytes)");
                foreach (var entry in review.RemovedOnServer) output.WriteLine($"  removed on server, here: {entry.Path} ({entry.Size} bytes)");
                output.WriteLine("Check every entry. To accept them all (each remaining copy moves to that side's .medal-sync-trash folder): "
                    + $"medal-sync ascent removals --in \"{outFile}\" --apply. To copy them back instead, add --restore.");
                return 0;
            }
            var reviewed = Json.ReadFile<AscentRemovalReview>(inFile!, "Ascent removal review");
            var (files, bytes) = sync.ApplyRemovals(reviewed, restore);
            output.WriteLine(restore
                ? $"Copied back and verified {files} file(s) ({Storage.StorageVolume.Gb(bytes)})."
                : $"Accepted {files} removal(s) ({Storage.StorageVolume.Gb(bytes)}); the remaining copies are in the .medal-sync-trash folders, not deleted.");
            return 0;
        }
        catch (StorageOfflineException ex)
        {
            output.WriteLine($"Waiting for the server: {ex.Message}");
            return 3;
        }
        finally { exclusive.ReleaseMutex(); }
    }

    private static AscentSyncConfig Require(LocalState state) =>
        AscentSyncConfig.TryLoad(state)
        ?? throw new UnsafeOperationException($"Ascent mode is not set up on this PC ('{AscentSyncConfig.PathIn(state)}' does not exist). Run 'medal-sync ascent init' first.");

    private static void Explain(AscentPlan plan, TextWriter output)
    {
        foreach (string conflict in plan.Conflicts)
            output.WriteLine($"  conflict: {conflict} differs in size here and on the server; neither copy is touched. Rename one of them to keep both.");
        if (plan.HasRemovals)
            output.WriteLine("  Some clips were removed on one side. They are neither copied back nor deleted until you review them: medal-sync ascent removals --out FILE");
    }
}
