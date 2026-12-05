using MedalSync.Config;
using MedalSync.Library;
using MedalSync.Session;
using MedalSync.Storage;

namespace MedalSync.Platform;

/// <summary>Session storage for Medal recordings written directly into a persistent local copy.</summary>
internal sealed class DirectClipStorage(MedalSyncConfig config, LocalState state, double bitrateMbps) : IClipMount
{
    public bool IsRunning { get; private set; }

    public void Attach(string session)
    {
        if (state.HasMountLogin(session) || HasPendingCache(config.SessionCacheDirectory(session)))
            throw new UnsafeOperationException("This session used the clip drive. Restore its previous configuration and finish it before enabling direct recording.");
        IsRunning = true;
    }

    private static bool HasPendingCache(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        return !AbortedStartRecovery.CacheIsEmptyOrAbsent(path, allowEmptyDirectories: true);
    }

    public void Start(string session, bool forRecording)
    {
        var health = Health();
        if (!health.Healthy) throw new UnsafeOperationException(health.Detail);
        if (forRecording)
        {
            var capacity = CapacityAdmission.ForRecording(config, config.CacheRoot, bitrateMbps, 0, StorageVolume.Describe).Single();
            if (!capacity.Admitted) throw new UnsafeOperationException(capacity.Summary);
        }
        Attach(session);
    }

    public MountHealth Health()
    {
        var capture = config.RecordingCapture;
        var marker = capture.Append(MedalSyncConfig.StorageMarker);
        try
        {
            var info = new FileSystemProbe().Probe(marker, capture);
            if (!info.Exists || info.IsDirectory || info.HasReparsePoint || File.ReadAllText(marker.Display).Trim() != config.LibraryId)
                return new MountHealth(false, $"The local recording folder '{capture.Display}' does not identify this Medal library.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MountHealth(false, $"The local recording folder '{capture.Display}' could not be checked.", Retryable: true);
        }
        return new MountHealth(true, $"Medal records directly to {capture.Display}.");
    }

    public DrainVerdict Drain()
    {
        var health = Health();
        return health.Healthy ? new DrainVerdict(DrainState.Drained, [], 0, 0) : DrainVerdict.Unknown(health.Detail);
    }

    public bool Stop()
    {
        IsRunning = false;
        return true;
    }

    public void Forget(string session, long generation) { }
    public void RetainAbortedStart(string session) { }
}
