using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using MedalSync.Config;
using MedalSync.Coordination;
using MedalSync.Session;
using MedalSync.Storage;

namespace MedalSync.Platform;

/// <summary>
/// The rclone + WinFsp drive for one session. Not exercised by automated tests:
/// it needs WinFsp and the server, and Gate B of the plan is its acceptance test.
/// Its decisions (arguments, drain verdicts, capacity) are the tested pure parts.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class RcloneClipMount(MedalSyncConfig config, LocalState state, double bitrateMbps, IClock clock) : IClipMount
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(60);

    private Process? _process;
    private string? _session;
    private RcloneControl? _control;
    private readonly MountUploadLimit _uploadLimit = new(config.Mount);

    private string DriveRoot => config.DriveRoot.Display;

    public bool IsRunning => (_process is { HasExited: false }) || Directory.Exists(DriveRoot);

    public void Start(string session, bool forRecording)
    {
        if (Directory.Exists(DriveRoot))
        {
            throw new UnsafeOperationException($"{DriveRoot} is already in use. medal-sync never picks a different drive letter; free {DriveRoot} first.");
        }
        string rclone = config.ExpandedRclonePath;
        if (!File.Exists(rclone)) throw new UnsafeOperationException($"rclone is not installed at '{rclone}'.");
        string cache = config.SessionCacheDirectory(session);
        // Finishing uploads needs no new space: the pending files are already on the SSD.
        if (forRecording) Admit(cache);
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(state.LogDirectory);
        var secret = state.SessionSecret(session, clock.Now);
        var start = new ProcessStartInfo(rclone)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        foreach (string argument in MountPlan.Arguments(config.MountSettings(session, Path.Combine(state.LogDirectory, $"rclone-{session}.log"), forRecording)))
        {
            start.ArgumentList.Add(argument);
        }
        // Only the settings chosen here: a user-level RCLONE_* variable (for
        // example one disabling control-API authentication) must not leak in.
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(key);
        }
        start.Environment[MountPlan.ControlUserVariable] = secret.User;
        start.Environment[MountPlan.ControlPasswordVariable] = secret.Password;
        // Never read a personal rclone.conf: the local backend needs no remotes.
        start.Environment["RCLONE_CONFIG"] = Path.Combine(state.Root, "rclone-empty.conf");
        Attach(session);
        _process = Process.Start(start) ?? throw new UnsafeOperationException("rclone did not start.");
        _uploadLimit.Started(forRecording);
        var deadline = clock.Now + StartTimeout;
        while (!(Directory.Exists(DriveRoot) && Control()?.Call("core/version") is not null))
        {
            if (_process.HasExited) throw new UnsafeOperationException($"rclone exited with code {_process.ExitCode}; see {state.LogDirectory}.");
            if (clock.Now >= deadline) throw new UnsafeOperationException($"{DriveRoot} did not appear within {StartTimeout.TotalSeconds:0} seconds.");
            clock.Sleep(TimeSpan.FromMilliseconds(500));
        }
        // Preload Medal's directory lookups for playback. A drive opened only to drain its cache needs no preload.
        if (forRecording && Control()?.Call("vfs/refresh", "{\"recursive\":\"true\"}", TimeSpan.FromMinutes(10)) is null)
        {
            throw new UnsafeOperationException("rclone could not read the clip folders on the server.");
        }
    }

    private void Admit(string cache)
    {
        long pending = Directory.Exists(cache)
            ? new DirectoryInfo(cache).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
            : 0;
        // Measured on the volumes that really hold the folders: a drive letter can be a subst alias,
        // and a disk can be mounted inside a folder on another drive.
        foreach (var verdict in CapacityAdmission.ForRecording(config, cache, bitrateMbps, pending, StorageVolume.Describe))
            if (!verdict.Admitted) throw new UnsafeOperationException(verdict.Summary);
    }

    public MountHealth Health()
    {
        var control = Control();
        if (control is null) return new MountHealth(false, "This PC does not know the drive's session.");
        string? stats = control.Call("vfs/stats");
        if (stats is null) return new MountHealth(false, "rclone's local status API is not answering. Upload status is unknown; keep Medal open while it recovers.", Retryable: true);
        try
        {
            using var document = JsonDocument.Parse(stats);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("fs", out var fs) || fs.ValueKind != JsonValueKind.String
                || !VfsStatus.SameRemote(fs.GetString()!, config.MountRemote))
            {
                return new MountHealth(false, ClipDriveText.NotServing(config));
            }
        }
        catch (JsonException)
        {
            return new MountHealth(false, "rclone answered with something that is not its status.");
        }
        string marker = config.Capture.Append(MedalSyncConfig.StorageMarker).Display;
        try
        {
            if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != config.LibraryId)
            {
                return new MountHealth(false, $"{marker} does not identify library {config.LibraryId}.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The marker is read through the drive, so a brief storage error surfaces here: unknown, not wrong.
            return new MountHealth(false, $"{marker} could not be read; the clip drive status is unknown.", Retryable: true);
        }
        if (!Directory.Exists(config.Capture.Display)) return new MountHealth(false, $"{config.Capture.Display} is missing.");
        return new MountHealth(true, ClipDriveText.Serving(config));
    }

    public DrainVerdict Drain()
    {
        var control = Control();
        if (control is null) return DrainVerdict.Unknown("This PC does not know the drive's session.");
        return VfsStatus.Evaluate(control.Call("vfs/stats"), control.Call("vfs/queue"), config.MountRemote);
    }

    public bool StoppedCacheHoldsNoUploads(string session) => !IsRunning
        && StoppedVfsCache.HoldsNoUnsentFiles(config.SessionCacheDirectory(session));

    public bool StoppedCacheMayHoldUploads(string session) => !IsRunning
        && !StoppedVfsCache.HoldsNoUnsentFiles(config.SessionCacheDirectory(session));

    public string? UseUploadLimit(bool recording) => _uploadLimit.Apply(Control(), recording);

    public string? ReleaseUploads(bool includeBuffer)
    {
        // Configured and serving primary storage directly. A drive started only to finish has the normal delay, but a
        // restarted companion cannot tell how its drive was started, so it releases as if it might hold.
        if (config.BufferHold(forRecording: true) is not { } hold) return null;
        var control = Control();
        if (control is null) return null;
        var queue = VfsStatus.Evaluate(control.Call("vfs/stats"), control.Call("vfs/queue"), config.MountRemote);
        if (queue.State == DrainState.Unknown) return HoldNotice;
        bool released = true;
        foreach (ulong id in UploadRelease.Due(queue.Uploads, UploadRelease.BufferPrefix(config.Capture), includeBuffer, hold,
            TimeSpan.FromSeconds(config.Mount.WriteBackSeconds)))
        {
            // An item that started uploading or was deleted since the listing is not found; that is not a failure.
            string body = JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = id, ["expiry"] = 0 });
            released &= control.Call("vfs/queue-set-expiry", body, TimeSpan.FromSeconds(5)) is not null || !StillQueued(control, id);
        }
        return released ? null : HoldNotice;
    }

    private const string HoldNotice = "Saved clips could not be released for upload; they upload when the replay-buffer hold ends. Recording continues and nothing is lost.";

    private bool StillQueued(RcloneControl control, ulong id) =>
        VfsStatus.Evaluate(control.Call("vfs/stats"), control.Call("vfs/queue"), config.MountRemote) is not { State: not DrainState.Unknown } now
        || now.Uploads.Any(u => u.Id == id && !u.Uploading);

    public bool Stop()
    {
        Control()?.Call("core/quit");
        var deadline = clock.Now + StopTimeout;
        while (IsRunning && clock.Now < deadline) clock.Sleep(TimeSpan.FromMilliseconds(500));
        return !IsRunning;
    }

    /// <summary>
    /// Deletes a finished session's cache folder and control login. Only called
    /// after its uploads drained and the drive stopped, so the folder holds
    /// nothing the server lacks.
    /// </summary>
    public void Forget(string session, long generation)
    {
        if (!CoordinationStore.IsValidId(session)) throw new ArgumentException("Invalid session ID.", nameof(session));
        if (IsRunning) throw new IOException($"{DriveRoot} is still mounted; the session's cache is kept.");
        if (_session == session)
        {
            _control?.Dispose();
            _control = null;
            _session = null;
        }
        FinishedSessionCleanup.Forget(state, config.LibraryId, session, config.SessionCacheDirectory(session), generation, clock.Now);
    }

    public IReadOnlyList<string> CleanupFinished() =>
        FinishedSessionCleanup.Retry(state, config.LibraryId, config.SessionCacheDirectory, except: _session);

    public void RetainAbortedStart(string session)
    {
        if (IsRunning) throw new IOException("The clip drive is still running; aborted-start evidence was not moved.");
        state.RetainAbortedStart(session, config.LibraryId, config.SessionCacheDirectory(session), clock.Now);
        if (_session != session) return;
        _control?.Dispose();
        _control = null;
        _session = null;
    }

    private RcloneControl? Control()
    {
        if (_session is null) return null;
        if (_control is null)
        {
            var secret = state.SessionSecret(_session, clock.Now);
            _control = new RcloneControl(config.Mount.ControlPort, secret.User, secret.Password);
        }
        return _control;
    }

    /// <summary>Lets a restarted companion talk to the drive of a session it already owns.</summary>
    public void Attach(string session)
    {
        if (_session == session) return;
        _control?.Dispose();
        _control = null;
        _session = session;
        _uploadLimit.Reset();
    }
}

/// <summary>
/// Clip drive health wording. The drive serves <see cref="MedalSyncConfig.MountRemote"/>, which is the
/// local copy when one is set, so messages name that and mention the primary only when it differs.
/// </summary>
internal static class ClipDriveText
{
    public static string Serving(MedalSyncConfig config) => $"{config.DriveRoot.Display} serves {config.MountRemote}{Primary(config)}.";

    public static string NotServing(MedalSyncConfig config) => $"{config.DriveRoot.Display} is not serving {config.MountRemote}{Primary(config)}.";

    private static string Primary(MedalSyncConfig config) =>
        config.MountRemote == config.Remote ? "" : $" (the local copy of primary storage {config.Remote})";
}
